-- SmartSolar Business V4 — POST-MIGRATION verification (read-only). Run right after 20261211155912_ContractSignBeforeDepositAndDirectCash is applied,
-- and again after the old API instances are gone (a deposit settled by an old instance meanwhile has no deposit_paid_at; see check 2).

BEGIN TRANSACTION READ ONLY;

-- 1. The latest applied migration: 20261211155912_ContractSignBeforeDepositAndDirectCash, or a later one (e.g. 20261212060559_SimplifiedInstallationStartAndNoRefund).
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1;   -- expected: V4 (20261211155912_…) or later

-- 2. Deposit timestamp backfill: every paid deposit has its contract's deposit_paid_at — expected 0 rows.
--    Non-zero after the rollout → re-run the idempotent backfill statement (step 1 of the migration SQL) during a quiet period.
SELECT c.id, c.contract_number, i.paid_at
FROM customer_contract c JOIN contract_installment i ON i.contract_id = c.id AND i.kind = 'DEPOSIT' AND i.status = 'PAID'
WHERE c.deposit_paid_at IS NULL;

-- 3. No approved-but-unsigned V3 draft is left in APPROVED (APPROVED now means countersigned) — expected 0.
SELECT count(*) AS draft_still_approved FROM customer_contract WHERE status = 'DRAFT' AND technical_review_status = 'APPROVED';

-- 4. The relaxed cash rule and the updated 30/70 guard are in place.
SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_payment_attempt_cash_confirmation';   -- no evidence_file_id condition
SELECT pg_get_functiondef('ss_payment_plan_contract_transition'::regproc) LIKE '%contract_in_app_signature%' AS guard_accepts_in_app_signatures;   -- true

-- 5. Receipts unchanged by the migration (compare with the preflight counts).
SELECT kind, status, count(*) FROM cash_receipt_submission GROUP BY 1, 2 ORDER BY 1, 2;

-- 6. Readiness view of 30/70 contracts: SIGNED without deposit = waiting for the deposit; SIGNED with deposit = installable.
SELECT status, (deposit_paid_at IS NOT NULL) AS deposit_paid, coalesce(technical_review_status, '(legacy)') AS review, count(*)
FROM customer_contract WHERE payment_plan IS NOT NULL GROUP BY 1, 2, 3 ORDER BY 1, 2, 3;

ROLLBACK;
