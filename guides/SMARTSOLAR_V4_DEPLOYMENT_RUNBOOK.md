# SmartSolar Business V4 — Deployment Runbook (contract signing before deposit, technician direct cash)

> Scope: backend build of branch `feat/warranty-extension` on top of `a36a92c` (Business V3) + the V4 changes, and the single migration
> `20261211155912_ContractSignBeforeDepositAndDirectCash`. **Nothing in this runbook has been executed against production.** Every step that writes
> to production (backup excepted) needs the owner's explicit approval at the time it is run.

Related files:
- `guides/sql/business-v4-preflight-readonly.sql` — read-only preflight (rolled-back READ ONLY transaction).
- `guides/sql/business-v4-contract-sign-before-deposit-and-direct-cash.idempotent.sql` — idempotent migration SQL, V3 → V4 only (generated with `dotnet ef migrations script 20261211072726_BusinessV3StructuredWarranty 20261211155912_ContractSignBeforeDepositAndDirectCash --idempotent`). The file starts with a UTF-8 BOM; `psql -f` handles it, but don't prepend lines without stripping it.
- `guides/sql/business-v4-postmigration-verify-readonly.sql` — read-only post-migration verification.
- `guides/SMARTSOLAR_CONTRACT_AND_CASH_PAYMENT_V4_FE_HANDOFF.md` — client changes (web + mobile must ship the V4 screens).

---

## 0. What the migration does (and does not do)

| Step | Change | Reversible by Down? |
|---|---|---|
| Schema | adds nullable `customer_contract.deposit_paid_at`; recreates `ck_payment_attempt_cash_confirmation` as "CASH + PAID ⇒ confirmer and reference" (no evidence file needed) | yes (column dropped; V3 check restored `NOT VALID` so V4 cash rows survive) |
| Data 1 | `deposit_paid_at` ← paid time of each PAID deposit installment (only where NULL; idempotent) | column dropped |
| Data 2 | 30/70 contracts `DRAFT` + review `APPROVED` (V3 "approved, deposit not paid") → review `PENDING_REVIEW` = finalized, open for signatures; fingerprint and approved revision kept | **no** (an `APPROVED` written later by V4 means "countersigned"; the two cannot be told apart) |
| Data 3 | **none**: SUBMITTED technician cash receipts are left untouched (see §3) | – |
| Guard | `ss_payment_plan_contract_transition()` also accepts `DRAFT → SIGNED` with both in-app signatures of the current session | yes (V3 function restored) |

The migration never marks a payment PAID and never deletes a receipt, signature, snapshot, event or signatory.

---

## 1. Production preflight (read-only, owner runs it)

```bash
# Supavisor ignores PGOPTIONS; the script opens its own READ ONLY transaction and rolls it back.
psql "$PROD_DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/business-v4-preflight-readonly.sql > v4-preflight-$(date +%Y%m%d%H%M).txt
```

Go / no-go:

| Check (section of the script) | Expected | If not |
|---|---|---|
| 1. latest applied migration | `20261211072726_BusinessV3StructuredWarranty`, V4 absent | **Stop.** If production is behind V3, the earlier migrations (2026-12-03 … V3, including the irreversible `20261203185505_LegacySchemaCleanup`) must be deployed first with their own runbooks; then generate the idempotent script from production's actual last migration (`dotnet ef migrations script <last-applied> 20261211155912_ContractSignBeforeDepositAndDirectCash --idempotent`) and rehearse it on a restored backup |
| 2a. DRAFT + APPROVED | listed; these become "open for signatures" | note the count (post-check 3 compares) |
| 2b. PENDING_REVIEW without fingerprint | listed | after V4 the technician must **finalize** them again (they are not signable as is); tell the field team |
| 2c. approved drafts with an open deposit payment | ideally 0 | a PayOS link paid after the cutover still settles (deposit-first path → `AWAITING_SIGNATURE`, then both sign in the app). Prefer letting them expire / be cancelled before the window |
| 2e. deposits to backfill | count = rows the migration will fill | – |
| 3. receipts by status, `SUBMITTED` detail | **0 SUBMITTED** (target) | drain the queue first (§2 step 3); any left stay open and are closed by the technician's V4 confirmation |
| 4. active Manager signatories | **≥ 1** (Manager role, active account, unrevoked) | configure before go-live (§4); Admin-held authorizations from V3 no longer count |
| 5. constraints / trigger / guard function | present as listed | stop: schema drift, investigate |
| 6. PAID cash attempts without confirmer or reference | 0 | stop: the new check would reject them at migration time |
| 7. customer-signed, awaiting company signature | listed | a Manager signatory countersigns them after the cutover |

---

## 2. Order of operations (maintenance window recommended)

Mixed writers are the main risk. A V3 instance still running after the migration can, for example:
- approve a draft (writes `DRAFT + APPROVED`, which V4 reads as "countersigned");
- accept a cash receipt as Sales;
- settle a deposit without `deposit_paid_at`.

The V3 build does not refuse to run on the V4 schema, because its own migrations are all applied. So **no V3 instance may serve requests once the migration has run.**

| # | Step | Command / action | Verify | Recovery |
|---|---|---|---|---|
| 1 | Freeze the build | build the image from the reviewed commit; record the image digest | `docker image inspect` digest noted | – |
| 2 | Preflight | §1 | go / no-go table all green | stop |
| 3 | Drain the V3 receipt queue | on V3 (still live): Sales accepts / rejects every `SUBMITTED` receipt; announce to technicians that no new receipts are sent after time T | preflight §3 shows 0 SUBMITTED | leftovers are safe (stay open; technician confirms in V4) |
| 4 | Backup | `pg_dump -Fc --no-owner "$PROD_DATABASE_URL" > smartsolar-pre-v4-$(date +%Y%m%d%H%M).dump && shasum -a 256 smartsolar-pre-v4-*.dump`; restore test into a disposable `pgvector/pgvector:pg17` container | dump restores; row counts of `customer_contract`, `payment_attempt`, `contract_installment`, `cash_receipt_submission` match production | no change yet |
| 5 | Rehearsal | on the restored copy: `psql -f …idempotent.sql`, then the post-migration script; run it a second time (idempotent) | all post-checks OK; second run changes nothing | fix before touching production |
| 6 | Stop V3 writers | scale every V3 API instance to 0 (and any other process using the V3 image: workers run in-process with the API) | no app sessions: `SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND application_name NOT IN ('psql') AND backend_type = 'client backend'` | start V3 again (nothing changed yet) |
| 7 | Apply the migration | `psql "$PROD_DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/business-v4-contract-sign-before-deposit-and-direct-cash.idempotent.sql` (the script is one `START TRANSACTION … COMMIT`; do not add `-1`) **or** `dotnet ef database update 20261211155912_ContractSignBeforeDepositAndDirectCash` from the frozen build | exit 0; `__EFMigrationsHistory` latest = V4 | the transaction rolled back as a whole: start V3 again. After a commit: see §7 |
| 8 | Post-migration verification | `psql … -f guides/sql/business-v4-postmigration-verify-readonly.sql` | every check at its expected value (0 missing `deposit_paid_at`, 0 DRAFT + APPROVED, receipts identical to preflight) | re-run the idempotent script (steps 1–2 are idempotent) |
| 9 | Start V4 | deploy the frozen image (same env as V3; no new settings are required by V4) | `/health/ready` 200 (§5) | §7 |
| 10 | Signatories | §4 (if preflight §4 was 0, do it **before** announcing V4) | readiness `COMPANY_SIGNATORY` ready | – |
| 11 | Clients | release web + mobile V4 screens (FE handoff). Old mobile builds get `410 ENDPOINT_RETIRED` on the receipt and approval routes | – | – |
| 12 | Smoke tests | §6 | all pass | §7 |
| 13 | Re-verify | post-migration script again after 1 h and after 24 h | still all OK | non-zero `deposit_paid_at` gap ⇒ re-run statement 1 of the migration SQL (idempotent) |

If a rolling deploy cannot be avoided (V3 and V4 overlap for minutes):
- keep the overlap as short as possible;
- re-run data statements 1 and 2 of the idempotent script after the last V3 instance is gone (they only touch rows that still need it);
- then re-run the post-migration verification.

V4 also fills `deposit_paid_at` itself when a deposit-first contract becomes SIGNED.

---

## 3. Pending receipts, traceability and double payment

- Receipts (`cash_receipt_submission`) are kept forever, and nothing deletes or rewrites them:
  - ACCEPTED and REJECTED rows stay as they are, with their reviewer and evidence file;
  - their payments keep `evidence_file_id`.
- A receipt still `SUBMITTED` at cutover:
  - its payment stays `PENDING`;
  - the customer **cannot cancel or switch to PayOS** (`409 PAYMENT_CASH_RECEIPT_UNDER_REVIEW`), so the money the technician holds cannot be paid a second time online;
  - the assigned technician confirms the cash in V4, which settles the payment once and sets the receipt to `WITHDRAWN` with the reason, in the same transaction.
- Nothing is ever marked PAID automatically. Tests:
  - `PostgresContractSigningAndCashV4Tests.The_v4_migration_moves_in_flight_data_deterministically_and_never_marks_anything_paid`;
  - `…The_v4_migration_keeps_representative_pre_v4_data_consistent_and_in_flight_work_continues`.

---

## 4. Manager signatory configuration

Only an **active Manager account** with an **unrevoked** signatory authorization can countersign. Admins cannot be authorized, and cannot countersign either (no bypass).

1. Admin signs in, then lists signatories: `GET /api/admin/contract-signatories`.
2. For each Manager who will sign contracts:

   ```
   POST /api/admin/contract-signatories
   { "userId": "<manager user id>", "title": "Giám đốc kỹ thuật", "mandateReference": "<số giấy ủy quyền>" }
   ```

   - `201` = authorized.
   - `409 CONTRACT_SIGNATORY_NOT_AUTHORIZED` = the account is not an active Manager, or already holds an active authorization.
3. A V3 authorization held by an Admin stays on record. It no longer signs, receives no "awaiting company signature" notification and is not counted by readiness. Revoke it for clarity: `POST /api/admin/contract-signatories/{id}/revoke { "reason": "Business V4: Manager-only countersignature" }`.
4. Verify:
   - `GET /api/admin/business-v3/readiness`: check `COMPANY_SIGNATORY` is ready and `activeSignatories` ≥ 1;
   - preflight §4 (read-only) gives the same count.
5. End-to-end proof in tests:
   - `ContractSigningAndCashV4EndpointsTests.An_admin_authorizes_a_manager_as_company_signatory_over_http_who_then_countersigns_and_a_revoked_authorization_cannot`;
   - `ContractSignBeforeDepositTests.SIGN10_…` (V3 Admin authorization ignored).

---

## 5. Swagger and readiness checks

| Check | Expected |
|---|---|
| `GET /health/live` | 200 |
| `GET /health/ready` | 200. A `503 SCHEMA_NOT_READY` means a migration is missing: the V4 build lists the pending ones in its log |
| Swagger (only if `Swagger:Enabled=true` in that environment) | the document loads, and lists `…/installments/{sequence}/payment/cash/confirm`, `…/quotations/{quotationId}/payment/cash/confirm`, `…/package-payments/{attemptId}/cash/confirm`, `/api/contracts/{contractId}/signing/reject` |
| `GET /api/admin/business-v3/readiness` (Admin/Manager token) | `configurationReady: true` (signatory, company identity, storage, fault codes, policies) |

---

## 6. Post-deployment smoke tests

Read-only, safe on production:
1. `/health/ready` 200; `/api/admin/business-v3/readiness` ready.
2. Retired routes answer `410 ENDPOINT_RETIRED`:
   - `POST /api/manager/contracts/{any}/technical-review/approve`;
   - `POST /api/manager/payments/cash-receipts/{any}/accept`;
   - the technician `POST /api/technician/contracts/{any}/installments/1/payment/cash-receipt` route.
3. A Manager lists the countersignature queue, and the contracts from preflight 2a/7 appear.
4. Payment desk (Sales):
   - `GET /api/manager/payments` works;
   - receipt history is readable;
   - no accept/reject action exists.

Controlled write tests, only with an internal test customer and the owner's approval:
1. **Signing.** Technician finalizes → customer signs → Manager countersigns, giving SIGNED and a PDF from the frozen snapshot. Check the deposit QR is refused before the countersignature and available after.
2. **Rejection.** On a second contract: Manager rejects with a reason → technician corrects and finalizes → both sign again.
3. **CASH.** Deposit by CASH, confirmed by the assigned technician: PAID, `confirmedByUserId` = technician, no receipt, schedule can be confirmed. Retry the confirmation: 200, unchanged.
4. **PayOS.** A small PayOS deposit on a test contract: the verified webhook settles it once.
5. **Post-check.** Re-run the post-migration script.

---

## 7. Rollback limits and recovery

| Situation | Recovery |
|---|---|
| Migration transaction failed | nothing committed. Fix, re-run; V3 can be restarted meanwhile |
| Migration committed, V4 not started yet, no V4 writes | `dotnet ef database update 20261211072726_BusinessV3StructuredWarranty` (Down) **or** restore the §2 backup. Down drops `deposit_paid_at` and restores the V3 guard and check; the former DRAFT + APPROVED contracts stay `PENDING_REVIEW` (V3 shows them as "submitted, not approved": a Manager re-approves them in V3) |
| V4 has written data (signed-before-deposit contracts, technician cash without evidence) | **do not roll the application back to V3.** V3 assumes "SIGNED ⇒ deposit paid" and would let such contracts be scheduled without the deposit. Fix forward on V4. Down remains technically possible (the V3 cash check is restored `NOT VALID`), but only together with a restore of the backup and re-entry of the payments taken since, so treat it as a disaster-recovery path |
| Data issue after go-live | statements 1–2 of the migration SQL are idempotent and safe to re-run; receipts and signatures are never deleted, so evidence is always available for a manual correction |

PayOS is unchanged: same gateway, webhook verification, order codes and reconciliation worker. During the stopped window, a PayOS payment made by a customer is picked up by the webhook retry or the reconciliation worker once V4 is up. No PayOS configuration change is needed.

---

## 8. Exact commands (nothing below has been run; each block needs the owner's go-ahead)

Placeholders:
- `<VPS>` — the SSH target;
- `<DEPLOY_DIR>` — the directory holding `docker-compose.pull.yml` and `.env` on the VPS;
- `<API_URL>` — the public API base URL, e.g. `https://api.example.vn`;
- `$PROD_DATABASE_URL` — the production connection URI. Export it in your shell only; never commit it.

Verified facts this section relies on (2026-12-12):
- the Release build has 0 errors and 0 warnings;
- `dotnet ef migrations has-pending-model-changes` reports no changes;
- the idempotent script SHA-256 is `74df5b62878fa3f21d5881fd97855cb6807b47bf8372f71fe39aa3f8396d4b46`.

### 8.1 Commit and push (workstation, repository root)

```bash
git status --short                      # review: V4 source, migration, tests, guides; no .env / secrets
git add -A src tests guides
git commit -m "feat: Business V4 contract signing before deposit and technician direct cash

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
git push origin feat/warranty-extension
export TAG=$(git rev-parse --short HEAD)
```

### 8.2 Build and push the image (workstation; the VPS is linux/amd64)

```bash
docker buildx build --builder smartsolar-multiarch --platform linux/amd64 \
  -t hoaikhoitran/smartsolar-api:$TAG --push .
docker buildx imagetools inspect hoaikhoitran/smartsolar-api:$TAG | head -5      # digest + platform
```

Swagger check of the exact image, before deploying (local, disposable):

```bash
docker run --rm -d --name v4-swagger -p 127.0.0.1:18081:8080 -e ASPNETCORE_ENVIRONMENT=Production -e Swagger__Enabled=true \
  -e RabbitMq__Enabled=false -e Redis__Enabled=false -e Email__Enabled=false -e Jwt__SigningKey=$(openssl rand -hex 32) \
  -e ConnectionStrings__DefaultConnection="<a local V4-migrated database>" \
  -e Frontend__EmailVerificationUrl=http://localhost/v -e Frontend__PasswordResetUrl=http://localhost/r -e Frontend__AccountSetupUrl=http://localhost/s \
  -e Payments__ReturnUrl=http://localhost/ok -e Payments__CancelUrl=http://localhost/cancel hoaikhoitran/smartsolar-api:$TAG
curl -s http://127.0.0.1:18081/swagger/v1/swagger.json | jq -r '.paths | keys[]' | grep -E 'cash/confirm|signing/reject|contract-signatories'
docker rm -f v4-swagger
```

### 8.3 Preflight and backup (read-only, then a dump)

```bash
psql "$PROD_DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/business-v4-preflight-readonly.sql | tee v4-preflight-$(date +%Y%m%d%H%M).txt
# If psql is not installed locally:
docker run --rm -i -e PGURL="$PROD_DATABASE_URL" pgvector/pgvector:pg17 sh -c 'psql "$PGURL" -v ON_ERROR_STOP=1 -f -' \
  < guides/sql/business-v4-preflight-readonly.sql | tee v4-preflight-$(date +%Y%m%d%H%M).txt

docker run --rm -e PGURL="$PROD_DATABASE_URL" -v "$PWD":/out pgvector/pgvector:pg17 \
  sh -c 'pg_dump -Fc --no-owner "$PGURL" > /out/smartsolar-pre-v4-$(date +%Y%m%d%H%M).dump'
shasum -a 256 smartsolar-pre-v4-*.dump
```

Go / no-go: see §1. A latest migration other than `20261211072726_BusinessV3StructuredWarranty` means **stop**.

### 8.4 Stop the V3 API (VPS) — no V3 writer may run once the migration is applied

```bash
ssh <VPS>
cd <DEPLOY_DIR>
grep '^API_IMAGE_TAG=' .env | tee ~/api-image-tag.before        # rollback tag
docker compose -f docker-compose.pull.yml stop api
```

### 8.5 Apply the V4 migration (workstation)

```bash
shasum -a 256 guides/sql/business-v4-contract-sign-before-deposit-and-direct-cash.idempotent.sql   # must equal 74df5b62…4b46
psql "$PROD_DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/business-v4-contract-sign-before-deposit-and-direct-cash.idempotent.sql
psql "$PROD_DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/business-v4-postmigration-verify-readonly.sql | tee v4-postverify-$(date +%Y%m%d%H%M).txt
```

Do not add `-1`: the script is a single `START TRANSACTION … COMMIT`. If it fails, nothing is committed; start the V3 API again (`docker compose … up -d --no-deps api` with the old tag).

### 8.6 Pull and restart the V4 API (VPS)

```bash
cd <DEPLOY_DIR>
sed -i "s/^API_IMAGE_TAG=.*/API_IMAGE_TAG=$TAG/" .env          # use the tag pushed in 8.2
docker compose -f docker-compose.pull.yml pull api
docker compose -f docker-compose.pull.yml up -d --no-deps api
docker compose -f docker-compose.pull.yml ps api
docker compose -f docker-compose.pull.yml logs --since 5m api | grep -Ei "crit|fail|SCHEMA_NOT_READY" || echo "no startup errors"
```

### 8.7 Health, Swagger and business smoke checks

```bash
curl -fsS <API_URL>/health/live && curl -fsS <API_URL>/health/ready          # 200 / 200 (503 SCHEMA_NOT_READY = migration missing)
curl -s -o /dev/null -w '%{http_code}\n' <API_URL>/swagger/v1/swagger.json     # 404 unless Swagger:Enabled=true there (checked in 8.2)

ADMIN=$(curl -s <API_URL>/api/auth/login -H 'Content-Type: application/json' \
  -d '{"email":"<admin email>","password":"<admin password>"}' | jq -r '.data.accessToken')
curl -s <API_URL>/api/admin/business-v3/readiness -H "Authorization: Bearer $ADMIN" | jq '.data.checks[] | select(.code=="COMPANY_SIGNATORY")'
curl -s <API_URL>/api/admin/contract-signatories -H "Authorization: Bearer $ADMIN" | jq '.data'
# Authorize a Manager if none is active (§4):
curl -s <API_URL>/api/admin/contract-signatories -H "Authorization: Bearer $ADMIN" -H 'Content-Type: application/json' \
  -d '{"userId":"<manager user id>","title":"Giám đốc kỹ thuật","mandateReference":"<số ủy quyền>"}' | jq '.isSuccess, .error'

# Retired routes answer 410 ENDPOINT_RETIRED (no data is changed):
MANAGER=$(curl -s <API_URL>/api/auth/login -H 'Content-Type: application/json' \
  -d '{"email":"<manager email>","password":"<manager password>"}' | jq -r '.data.accessToken')
curl -s -X POST <API_URL>/api/manager/contracts/00000000-0000-0000-0000-000000000000/technical-review/approve \
  -H "Authorization: Bearer $MANAGER" | jq -r '.error.code'                                                     # ENDPOINT_RETIRED
curl -s <API_URL>/api/manager/contracts/technical-reviews -H "Authorization: Bearer $MANAGER" | jq '.data.totalItems'   # countersignature queue
```

Then run the controlled write smoke tests of §6 with the internal test customer:
- sign → countersign → deposit CASH confirmed by the technician;
- reject → re-sign;
- a small PayOS deposit.

Re-run the post-migration script after 1 h and after 24 h.

### 8.8 Rollback (see §7 for the limits)

```bash
cd <DEPLOY_DIR>
sed -i "s/^API_IMAGE_TAG=.*/$(cat ~/api-image-tag.before)/" .env
docker compose -f docker-compose.pull.yml pull api && docker compose -f docker-compose.pull.yml up -d --no-deps api
```

Roll the application back to V3 **only** if V4 has written nothing (no in-app signature before a deposit, no technician cash confirmation). Otherwise fix forward, or restore the 8.3 dump.
