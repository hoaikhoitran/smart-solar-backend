# 15 — Production preflight and deployment runbook: `20261203164330_DatabaseIntegrityHardening`

**Audience:** the operator who will run the deployment once the owner approves it.
**Status:** NOT EXECUTED anywhere except disposable local PostgreSQL. Every step that touches a shared or production database requires the owner's explicit
approval at that time. The live preflight result is recorded in `16_LIVE_PREFLIGHT_REPORT.md`.

**Revision 2 (2026-12-04), safety corrections:** separate production / restore connection variables (§Connections); the rehearsal refuses to run on
anything but the restored database (§4); libpq URIs and Npgsql connection strings are no longer mixed; the rollback can no longer drop a conflicting
pre-existing object (§8, `15b_guarded_rollback.sql`); the lock-timeout statement is corrected (§5); secrets and customer data are kept out of logs and
documents (§Secrets). Authorization and payment-ownership findings are now **release blockers** (§1).

**Revision 3 (2026-12-04, owner-approved):**
- **Ownership-safe rollback.** The migration's own Down now drops only objects that the migration created. Each object it creates carries an
  ownership marker (a comment set in the same transaction as the creation). Down checks all 42 names before dropping anything, never uses CASCADE,
  and records the rollback only when nothing of the migration is left.
- **15b regenerated.** `15b_guarded_rollback.sql` is now the EF-generated Down script, so EF and psql behave identically (§8).
- **Q47 added.** It finds duplicate `payment_attempt_item(payment_attempt_id, contract_installment_id)` pairs.
- **Live preflight executed** on the approved Supabase database (results in document 16).
- **P06 rule made precise.** A table without RLS blocks the release only when `anon` or `authenticated` holds a privilege on it (§1).

**Rules for the whole procedure:**
- Read-only first; never repair data automatically.
- Never run the legacy cleanup (document 13) in the same release.
- Keep every command's output as evidence, redacted as in §Secrets.

## Connections

Two targets, two sets of variables, never shared. Each command names its target explicitly; no command relies on a default.

| Variable | Format | Used by | Example shape (no real values) |
|---|---|---|---|
| `PROD_DB_URI` | **libpq URI** (or `key=value` string) | `psql`, `pg_dump` | `postgresql://<user>@<host>:5432/postgres?sslmode=require` |
| `PROD_DB_NPGSQL` | **Npgsql connection string** | `dotnet ef … --connection` only | `Host=<host>;Port=5432;Database=postgres;Username=<user>;Passfile=<path>;SSL Mode=Require` |
| `RESTORE_DB_URI` | libpq URI | `psql`, `pg_restore` on the restored copy | `postgresql://postgres@127.0.0.1:55499/smartsolar_restore_rehearsal` |
| `RESTORE_DB_NPGSQL` | Npgsql connection string | `dotnet ef` on the restored copy | `Host=127.0.0.1;Port=55499;Database=smartsolar_restore_rehearsal;Username=postgres;Passfile=<path>` |
| `WORK` | directory **outside the repository**, mode 700 | dumps, scripts, outputs | `WORK=$(mktemp -d) && chmod 700 "$WORK"` |

- **The two formats are not interchangeable.** `psql`/`pg_dump`/`pg_restore` reject `Host=…;Port=…;` (Npgsql), and Npgsql rejects `postgresql://` URIs.
  The application's `ConnectionStrings__DefaultConnection` (e.g. in `.env`) is an **Npgsql** string: never paste it into `psql`. Suffixes such as
  `;Command Timeout=0` are Npgsql syntax only.
- **Passwords never appear in a variable, a command line or a URI** (command lines are visible in `ps` and shell history). Store them in `~/.pgpass`
  (mode 600); libpq reads it automatically and Npgsql through `Passfile=`.
- **Unset the libpq defaults** so that a forgotten argument cannot silently fall back to production: every command below is prefixed with
  `NOPG='env -u PGHOST -u PGPORT -u PGDATABASE -u PGUSER -u PGPASSWORD -u PGSERVICE -u PGSERVICEFILE'` (`$NOPG psql …`).
- Use the **direct connection or the session pooler** (Supabase port 5432), never the transaction pooler (6543): the migration uses session-level `SET`
  and `CREATE INDEX CONCURRENTLY`. The Supabase pooler ignores `PGOPTIONS`; session settings are therefore set inside each script.
- `PROD_*` is defined only in the shell that runs steps 1, 2, 3 (dump) and 5. Step 4 runs in a **separate shell** where `PROD_*` is not defined.

## Secrets and customer data

- Never run with `set -x`, never `echo`/`printenv` a connection variable, never commit or paste `.env`, `~/.pgpass` or connection strings.
- Preflight outputs contain row identifiers (UUIDs), never names, phones, e-mails or addresses; queries that would show personal data are not used.
  Before sharing an output, redact host names, `client_addr` values and role names (P00, P13).
- The dump (§3) contains all customer data: keep it in `$WORK` (mode 700), on an encrypted disk, never in the repository, a ticket or a chat;
  delete it (and the restore container) when the release is closed or as the owner's retention rule says.
- Documents record **redacted** identities only (e.g. `aws-0-ap-northeast-2.****.pooler.supabase.com`, database `postgres`).

## 0. Gates (all must be true before step 5)

| Gate | Evidence |
|---|---|
| Owner approval for this deployment window | written approval |
| Preflight (step 1) shows no blocking finding (deployment or release blocker) | saved, redacted outputs |
| Every API instance using the database identified, its build at or after the required commit (step 2) | saved outputs; otherwise **UNVERIFIED → stop** |
| Verified backup + restore test (step 3) | dump SHA-256, restore log, equal counts |
| Rehearsal on the restored copy (step 4), including the guarded rollback | logs, before/after catalog, durations |

## 1. Read-only preflight

Run `16a_preflight_readonly.sql` (all queries of `11_LIVE_READ_ONLY_PREFLIGHT.md` plus P00 and P08–P15; each in its own `BEGIN READ ONLY … ROLLBACK`,
`statement_timeout` 60 s, `lock_timeout` 1 s; validated on a disposable database: 54 blocks, 0 errors, writes refused; Q47 added in rev. 3 → 55 blocks, run live in 21 s with 0 errors):

```bash
$NOPG psql "$PROD_DB_URI" --no-psqlrc -X -v ON_ERROR_STOP=0 -f 16a_preflight_readonly.sql > "$WORK/preflight_$(date +%Y%m%dT%H%M%S).out" 2>&1
```

Check first that P00 shows `transaction_read_only = on` and the expected (redacted) database. Classify the results:

| Category | Queries | Effect |
|---|---|---|
| **Deployment blockers: integrity violations** (each blocks its constraint; with the single migration they block the whole deployment) | Q47 (duplicate pairs: the build of `ak_payment_attempt_item_attempt_installment` would fail); Q01, Q02 (H1); Q03 (H2); Q04, Q05 (H3); Q08, Q09 (H4); Q10 (H5); Q15 (H6); Q13 (H7); Q14 (H8); Q23 (H9, H10); Q19, Q20 (H11, H12); Q27 (H13–H15); Q32 (H16); Q11 (H18); Q12 (H26); Q16 (H19); Q21 (H20); Q24, Q25 (H21a/b); Q28 property part (H22); Q29 (H23, H25); Q07 (H24); P04 (hardening names already present); P08 (missing column); P03 (invalid index / NOT VALID constraint) | stop; report row ids to the owner; **no automatic repair** |
| **Release blockers: authorization and payment ownership** (no constraint fails, but a record is visible to or paid by the wrong customer) | Q06, Q17, Q18, Q22, Q26, Q28 owner part, Q31 | stop the release; report row ids; the owner decides each case. *Formerly "monitoring only"* |
| **Security blockers** | P07 / P11 (any privilege of `anon` or `authenticated` on an application table, sequence or view); P06 table without RLS **and** with such a privilege | stop; report |
| **Security findings (not blocking this migration)** | P06 tables without RLS that `anon`/`authenticated` cannot access (P11 empty); P12b default privileges | report to the owner; fix in a separate, approved change. The hardening does not change RLS or grants |
| **Historical (not a violation)** | Q30 (IoT owner snapshot differs from the current owner) | informational only; the snapshot records who owned the device at binding time and must not be "corrected" (H17 excluded on purpose) |
| **Deferred technician-profile findings** | Q33 | input to the deferred retargeting decision (R2) |
| **Identity references** | Q34, Q45 | informational; input to later work |
| **Legacy cleanup findings** | Q44, Q46, P05 | counts only; input to the separate cleanup plan (13); nothing is deleted |
| **Schema / security baseline** | P01, P02, P09, P10, P12, P12b, P15 | saved for the post-migration comparison |
| **Lock risk** | P14 (long transactions / idle in transaction) | if non-empty at deployment time, postpone the window |

H22, H23 and H25 stay **blocked until Q28 (property part) and Q29 return 0 rows** on the target database.

## 2. Identify every deployed build and connected instance

On the VPS (read-only commands; none of them prints a secret):

```bash
# 1. every running container, its image reference and start time
docker ps --no-trunc --format '{{.Names}}\t{{.Image}}\t{{.Status}}\t{{.CreatedAt}}'
# 2. for the API container (repeat for every API-like container from step 1)
C=smartsolar-api
docker inspect "$C" --format 'image_ref={{.Config.Image}} image_id={{.Image}} started={{.State.StartedAt}} restarts={{.RestartCount}}'
docker image inspect "$(docker inspect "$C" --format '{{.Image}}')" \
  --format 'id={{.Id}} digests={{json .RepoDigests}} created={{.Created}} labels={{json .Config.Labels}}'
# 3. which database it uses: host and database name only (password and user are cut off before printing)
docker inspect "$C" --format '{{range .Config.Env}}{{println .}}{{end}}' \
  | grep '^ConnectionStrings__DefaultConnection=' | tr ';' '\n' | grep -iE '^(ConnectionStrings__DefaultConnection=)?(Host|Database|Port)='
# 4. compose project, if any (labels only)
docker inspect "$C" --format '{{index .Config.Labels "com.docker.compose.project"}} {{index .Config.Labels "com.docker.compose.project.working_dir"}}'
# 5. embedded version, if the build recorded one
docker exec "$C" sh -c 'grep -ao "InformationalVersion[^\"]*" /app/SmartSolar.Api.dll | head -1' 2>/dev/null || true
```

Off the VPS, compare the digest with the registry (read-only): `docker buildx imagetools inspect hoaikhoitran/smartsolar-api:<tag>`, and match it to
the CI/build log that pushed that digest, which names the commit.

Do **not** run `docker inspect` without `--format`, `docker exec … env` or `printenv`: they print the container environment (connection strings,
keys).

Map the image to a commit:
- The `Dockerfile` adds **no commit label**, so the image itself does not record the commit.
- Compare the digest with the registry history: `docker buildx imagetools inspect hoaikhoitran/smartsolar-api:<tag>` (read-only) and the build/push
  log of that digest.
- Optionally read the assembly version: `docker exec smartsolar-api sh -c 'grep -ao "InformationalVersion[^\"]*" /app/SmartSolar.Api.dll | head -1'`.
  It contains a commit only if the build embedded one.
- **If no step yields the commit, record it as UNVERIFIED and do not deploy.**

On the database: P13 lists connected clients (aggregated, no query text). Through the Supabase pooler `client_addr` is the pooler, not the API host, and
a non-superuser may not see other roles' `client_addr`; in that case every instance must be identified on the hosts themselves (VPS, CI, developer
machines whose `.env` points at the database). An unknown client means an **UNVERIFIED** instance; stop.

Applied migrations: P00/P01. The target must be at `20261130175622_InstallationMaterialUsageAndRequestKeys` exactly. Any other last migration means
re-planning.

**Compatibility:** every identified build must be at or after the commit that introduced each written table. The hardening only refuses rows that no
reviewed write path produces (report 14 §5); a build older than the reviewed code is **not covered** by that review.

## 3. Backup and restore verification

```bash
# production shell: read-only dump
$NOPG pg_dump "$PROD_DB_URI" -Fc -f "$WORK/pre_hardening.dump"
shasum -a 256 "$WORK/pre_hardening.dump" | tee "$WORK/pre_hardening.dump.sha256"
```

In a **new shell without `PROD_*`**:

```bash
docker run -d --name restore-check -e POSTGRES_PASSWORD_FILE=/run/secrets/pw -v "$WORK/pw:/run/secrets/pw:ro" \
  -p 127.0.0.1:55499:5432 pgvector/pgvector:pg17        # $WORK/pw: random password, mode 600, also in ~/.pgpass for 127.0.0.1:55499
# wait for readiness; then create the database and the roles/extensions the dump expects (as in production: schema 'extensions', vector, anon, authenticated)
$NOPG psql "postgresql://postgres@127.0.0.1:55499/postgres" -v ON_ERROR_STOP=1 -c "CREATE DATABASE smartsolar_restore_rehearsal"
$NOPG pg_restore --no-owner --no-acl -d "$RESTORE_DB_URI" "$WORK/pre_hardening.dump"
```

Compare P02, P09 and the row counts of the key tables (P15, exact `count(*)`) between source and restore; they must be equal.
Note: `--no-acl` drops grants, so P07/P11/P12 cannot be compared on the copy; RLS/grants are verified on production only (§6).

## 4. Rehearsal on the restored copy

Generate the scripts **outside the repository** (design-time settings point to a dummy database; nothing is applied):

```bash
dotnet ef migrations script 20261130175622_InstallationMaterialUsageAndRequestKeys 20261203164330_DatabaseIntegrityHardening \
  --project src/SmartSolar.Infrastructure --startup-project src/SmartSolar.Api -o "$WORK/hardening_up.sql"
```

Every rehearsal command starts with a **target guard** that aborts unless it is connected to the restored database:

```bash
cat > "$WORK/guard_restore.sql" <<'SQL'
\set ON_ERROR_STOP on
DO $guard$ BEGIN
  IF current_database() <> 'smartsolar_restore_rehearsal' THEN
    RAISE EXCEPTION 'guard: connected to %, not the restored copy; nothing executed', current_database();
  END IF;
END $guard$;
SQL
R() { $NOPG psql "$RESTORE_DB_URI" --no-psqlrc -X -v ON_ERROR_STOP=1 -f "$WORK/guard_restore.sql" "$@"; }   # every call names RESTORE_DB_URI
```

Never run `psql -f hardening_up.sql` without an explicit connection argument (it would use the libpq defaults).

On the restored copy:
1. `R -f 16a_preflight_readonly.sql` → save (baseline).
2. `time R -f "$WORK/hardening_up.sql"`.
3. P02/P09 again: +26 FKs, +16 indexes, 0 not validated, last migration `…DatabaseIntegrityHardening`.
4. `time R -f 15b_guarded_rollback.sql` (the migration's Down), then compare the catalog with step 1: it must be **identical**. P01 must show the
   history row removed. P04 must be empty (no pre-existing object on the copy).
5. Up again.
6. Smoke-test the API against the copy (login, a project list, a contract view, a payment view) with an API configured with `RESTORE_DB_NPGSQL`.

Measure the duration of each phase; it is an **estimate** for the production window (production adds concurrent load, see §5).

Local rehearsal (disposable database migrated to the previous migration, empty tables) gave:

| State | FKs | Composite FKs | Indexes | Deferrable | Not validated | Catalog |
|---|---|---|---|---|---|---|
| Before | 332 | 5 | 549 | 2 | 0 | 1374 objects |
| After Up | 358 | 31 | 565 | 5 | 0 | 1416 objects |
| After EF Down (rev. 3) | 332 | 5 | 549 | 2 | 0 | identical to before, comments included |
| After psql Down (15b, rev. 3) | 332 | 5 | 549 | 2 | 0 | identical to before, comments included |
| After Up again | 358 | 31 | 565 | 5 | 0 | 26 constraints + 16 keys marked, 0 build indexes |

On the live database (document 16) the counts include 2 tables that EF does not manage (`knowledge_chunk`, `knowledge_chunk_openai_1536`, RAG
store): 120 tables, 336 FKs and 555 indexes before the migration; 362 FKs and 571 indexes are expected after it.

## 5. Controlled deployment

1. Announce a low-traffic window. Keep the running API online; no restart is required, because the API code is unchanged. Run P14 just before; if
   long transactions exist, postpone.
2. Apply **one** of (production shell):
   - `$NOPG psql "$PROD_DB_URI" --no-psqlrc -X -v ON_ERROR_STOP=1 -f "$WORK/hardening_up.sql"` (the rehearsed file; preferred)
   - `dotnet ef database update 20261203164330_DatabaseIntegrityHardening --connection "$PROD_DB_NPGSQL;Command Timeout=0" --project src/SmartSolar.Infrastructure --startup-project src/SmartSolar.Api`
3. Behaviour to expect:
   - **Phase 1** builds 16 unique indexes `CONCURRENTLY`: no write blocking, but two full scans per table (I/O and CPU), and each build first waits for
     the transactions already running on that table to finish.
   - **Phase 2** adds 26 constraints `NOT VALID`; each takes brief `SHARE ROW EXCLUSIVE` locks on two tables.
   - **Phase 3** validates each constraint with a full scan of the child table under `SHARE UPDATE EXCLUSIVE` (reads and writes continue; autovacuum and
     other DDL on that table wait).
   - **Final:** one short transaction verifies everything and records the history row.
   - **The migration is NOT atomic:** a failure leaves the finished steps in place and does not record the migration. See §7.
4. **What the 5 s `lock_timeout` does and does not guarantee:**
   - It bounds **each wait for a lock**, per statement. It does **not** bound the duration of the migration: index builds and validations take as long as
     the table sizes require (P15), and there is **no** `statement_timeout` on these statements (`Command Timeout=0`).
   - It does **not** mean zero service impact: while a DDL statement waits for its lock (up to 5 s), ordinary queries that need a conflicting lock on the
     same table queue **behind** it, so requests on that table can stall for up to 5 s per attempt; a retry after a timeout can stall them again.
   - The scans add load; the deferred constraints add a small check at each commit that writes the related rows.
   - Any write path not covered by the review that violates a new constraint fails with `23503` (HTTP 500) from the moment the constraint exists
     (Phase 2, even before validation).
   - The realistic duration is the rehearsal measurement (§4) plus margin for concurrent load; it is not "5 seconds".

## 6. Post-migration verification

Run `16a_preflight_readonly.sql` again and compare:

| Check | Expected |
|---|---|
| P02 / P09 | +26 FKs (358 on the reference schema), +16 indexes, 31 composite FKs, exclusion constraints unchanged, 0 not validated, 0 invalid indexes |
| P03 | no NOT VALID constraint; no invalid index |
| P04 | 26 constraints + 16 indexes present |
| Ownership | 26 constraints and 16 indexes carry the marker comment; no `…__hbuild` index left (query in 14 §3) |
| P00 / P01 | last migration `20261203164330_DatabaseIntegrityHardening` |
| P06, P07, P10, P11, P12, P12b | identical to the saved preflight output (RLS, policies and grants untouched) |
| Q01–Q34 | still 0 for every blocking query |
| API | smoke test as in step 4; then watch the logs for 7 days for PostgreSQL error `23503` (foreign key violation), which today surfaces as HTTP 500. Any occurrence is a real defect: collect the request, do not drop the constraint without the owner |

## 7. Recovery after a partial failure

The migration is safely re-runnable. **Run it again** after removing the cause:

| Situation left behind | What the re-run does |
|---|---|
| Lock timeout on any step | everything finished stays; the re-run continues |
| Key already finished by an earlier run (marked) | kept; the re-run builds a redundant index under the build name and drops it again (extra I/O, no lock on writes) |
| Leftover build index `…__hbuild` (valid or **INVALID**, interrupted `CONCURRENTLY` build) | dropped `CONCURRENTLY` and rebuilt |
| Index under the final name, valid and matching, **without** the marker | reused, never marked, never dropped by Down (treated as pre-existing) |
| Index under the final name, **INVALID**, without the marker | migration stops: the migration never builds under the final name, so it is not its own; resolve manually |
| Constraint present and matching (NOT VALID or validated) | kept; validated if needed; marked only if this migration created it |
| Object with one of the 42 names but a **different definition** | migration stops with `DatabaseIntegrityHardening: … already exists with a different definition`; the operator inspects it and resolves it with the owner (never automatic). Down (§8) would keep such an object: it carries no marker |
| Validation fails on data (`23503`) | migration stops; the preflight missed a row: run the matching Qnn, report to the owner, then either repair with approval or roll back (§8) |
| Migration history row missing | written only by the final transaction, after full verification; a re-run completes it |

## 8. Rollback

The migration's own Down (revision 3) is the rollback. Through EF or through `15b_guarded_rollback.sql` (the same SQL, generated by EF) it:

1. **Checks before dropping anything.** For all 42 names it checks the definition and the dependencies. If an object carries the marker but its
   definition changed, or if anything outside the migration depends on one of its objects (for example a constraint added later that uses one of
   its keys), it raises `Down refused, nothing was dropped: …` and lists every conflict.
2. **Drops only what the migration created.** It drops only objects carrying the ownership marker, re-checking each one at drop time, with
   `RESTRICT` and never `CASCADE`. An object that existed before the deployment under one of these names is kept, even with an identical definition,
   because Up reused it without marking it.
3. **Releases the keys without blocking writes.** It renames each key of the migration back to its build name, then drops it `CONCURRENTLY`.
4. **Records the rollback only when it is complete.** It removes the history row in the same transaction as a final check that no marked object and
   no build index is left. If Down stops part-way (for example on a lock timeout), the history row stays, so history and schema still agree, and
   running Down again completes it.

```bash
# production shell, explicit target, only with the owner's approval
$NOPG psql "$PROD_DB_URI" --no-psqlrc -X -v ON_ERROR_STOP=1 -f 15b_guarded_rollback.sql
# or, equivalently:
dotnet ef database update 20261130175622_InstallationMaterialUsageAndRequestKeys --connection "$PROD_DB_NPGSQL" \
  --project src/SmartSolar.Infrastructure --startup-project src/SmartSolar.Api
```

- **After a partial Up** (history not recorded), EF will not run Down. Use 15b; its history `DELETE` finds no row and does nothing.
- **On `Down refused`:** nothing was dropped. Report the listed objects to the owner and resolve them manually. Re-run only afterwards.
- **Pre-deployment evidence:** the live P04 output saved before the deployment (empty on 2026-12-04, document 16) proves that none of the 42 names
  existed. Together with the markers, it is the ownership record. Keep it with the deployment evidence.
- **Verified locally** (permanent tests in `PostgresIntegrityHardeningTests`):
  - Up → Down restores the previous catalog exactly, comments included.
  - Pre-existing identical objects are kept.
  - A key used by a later constraint, or a marked constraint whose definition changed, is refused before anything is dropped, and history is unchanged.
  - An interrupted Down completes on retry.
  - The generated script gave the same results through `psql`.
- **Limitations:**
  - The marker is an ordinary comment. Someone who overwrites or removes it with `COMMENT ON` turns the object into "not created by this
    migration", so Down keeps it (the safe direction). Someone who copies the exact marker onto a foreign object makes Down treat that object as
    the migration's own.
  - `pg_dump`/`pg_restore` keep comments, except with `--no-comments`. A copy restored that way would keep all 42 objects on rollback.
  - Between the guard and the drops, a concurrent DDL change is caught only by the per-object re-check, which stops the rollback at that point
    and leaves history unchanged.
- **Last resort:** restore the backup from step 3, only with the owner's approval. It would discard every write made since the dump. This migration
  changes no data, so a restore is not needed for it.
