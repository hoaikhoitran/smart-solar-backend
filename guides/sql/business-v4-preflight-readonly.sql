-- SmartSolar Business V4 — production PREFLIGHT (read-only).
-- Migration: 20261211155912_ContractSignBeforeDepositAndDirectCash. Run BEFORE applying it (and again right before the deployment window).
-- Every statement is a SELECT inside a READ ONLY transaction that is rolled back: nothing can be written.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/business-v4-preflight-readonly.sql

BEGIN TRANSACTION READ ONLY;

-- 1. Migration history: V3 (20261211072726_BusinessV3StructuredWarranty) must be the latest applied; V4 must not be applied yet.
SELECT "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 8;
SELECT
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211072726_BusinessV3StructuredWarranty')            AS v3_applied,
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') AS v4_already_applied,
    EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'customer_contract' AND column_name = 'deposit_paid_at')   AS deposit_paid_at_exists;

-- 2. 30/70 contracts by status and review state (what the migration and V4 will see).
SELECT status, coalesce(technical_review_status, '(legacy: none)') AS review, count(*) AS contracts
FROM customer_contract WHERE payment_plan IS NOT NULL
GROUP BY 1, 2 ORDER BY 1, 2;

-- 2a. Approved V3 drafts (DRAFT + APPROVED): the migration moves them to PENDING_REVIEW (finalized, fingerprint kept) — the customer signs next.
SELECT id, contract_number, technical_reviewed_at, technical_approved_revision, revision
FROM customer_contract WHERE payment_plan IS NOT NULL AND status = 'DRAFT' AND technical_review_status = 'APPROVED' ORDER BY technical_reviewed_at;

-- 2b. Submitted but never approved (PENDING_REVIEW without fingerprint): the technician must FINALIZE them again after V4 (they are not signable before).
SELECT id, contract_number, technical_submitted_at
FROM customer_contract WHERE payment_plan IS NOT NULL AND status = 'DRAFT' AND technical_review_status = 'PENDING_REVIEW' AND technical_approved_fingerprint IS NULL;

-- 2c. Approved V3 drafts with a deposit payment still open (PayOS link or cash choice): if paid, they follow the deposit-first path (AWAITING_SIGNATURE).
SELECT c.id, c.contract_number, a.id AS attempt_id, a.provider, a.status, a.amount, a.expires_at
FROM customer_contract c
JOIN contract_installment i ON i.contract_id = c.id AND i.kind = 'DEPOSIT'
JOIN payment_attempt a ON a.id = i.current_payment_attempt_id
WHERE c.payment_plan IS NOT NULL AND c.status = 'DRAFT' AND a.status IN ('PENDING', 'PROCESSING');

-- 2d. Deposit-first contracts waiting for signatures (AWAITING_SIGNATURE): in-app → customer then Manager countersignature; legacy paper flow unchanged.
SELECT c.id, c.contract_number, coalesce(c.technical_review_status, '(legacy)') AS review,
       (SELECT string_agg(g.party || ':' || g.status, ',') FROM contract_in_app_signature g WHERE g.contract_id = c.id) AS in_app_signatures,
       (SELECT string_agg(s.status, ',') FROM contract_signature_set s WHERE s.contract_id = c.id) AS paper_sets
FROM customer_contract c WHERE c.payment_plan IS NOT NULL AND c.status = 'AWAITING_SIGNATURE' ORDER BY c.contract_number;

-- 2e. Deposit-paid contracts: the migration backfills customer_contract.deposit_paid_at from these rows (expected backfill count).
SELECT count(*) AS deposits_paid_to_backfill FROM contract_installment WHERE kind = 'DEPOSIT' AND status = 'PAID';

-- 3. Cash receipts. SUBMITTED receipts are NOT changed by the migration: they keep blocking cancellation of their cash payment until the assigned technician
--    confirms the cash in V4 (which closes them). Recommended: drain the V3 review queue (accept/reject) before deploying V4 — target: 0 SUBMITTED.
SELECT kind, status, count(*) AS receipts, sum(amount) AS amount FROM cash_receipt_submission GROUP BY 1, 2 ORDER BY 1, 2;
SELECT r.id, r.kind, r.receipt_number, r.amount, r.submitted_at, r.collected_at, u.full_name AS collected_by, a.status AS payment_status
FROM cash_receipt_submission r
JOIN payment_attempt a ON a.id = r.payment_attempt_id
LEFT JOIN user_account u ON u.id = r.collected_by_user_id
WHERE r.status = 'SUBMITTED' ORDER BY r.submitted_at;

-- 3a. Open CASH payments without a receipt (V4: the assigned technician confirms them directly).
SELECT count(*) AS open_cash_choices, sum(amount) AS amount FROM payment_attempt WHERE provider = 'CASH' AND status IN ('PENDING', 'PROCESSING');

-- 4. Company signatories. V4: only an ACTIVE MANAGER with an active authorization countersigns; Admin-only authorizations no longer sign.
SELECT s.id AS signatory_id, s.user_id, u.full_name, u.status AS account_status, s.title, s.authorized_at,
       bool_or(r.code = 'MANAGER') AS is_manager, bool_or(r.code = 'ADMIN') AS is_admin
FROM contract_signatory s
JOIN user_account u ON u.id = s.user_id
LEFT JOIN user_role ur ON ur.user_id = s.user_id
LEFT JOIN role r ON r.id = ur.role_id
WHERE s.revoked_at IS NULL
GROUP BY s.id, s.user_id, u.full_name, u.status, s.title, s.authorized_at
ORDER BY s.authorized_at;
-- Must be >= 1 before go-live (otherwise no contract can be countersigned):
SELECT count(DISTINCT s.user_id) AS active_manager_signatories
FROM contract_signatory s
JOIN user_account u ON u.id = s.user_id AND u.status = 'ACTIVE' AND u.deleted_at IS NULL
JOIN user_role ur ON ur.user_id = s.user_id
JOIN role r ON r.id = ur.role_id AND r.code = 'MANAGER'
WHERE s.revoked_at IS NULL;

-- 5. Constraints and guards the migration replaces / relies on.
SELECT conname, pg_get_constraintdef(oid) AS definition FROM pg_constraint
WHERE conname IN ('ck_payment_attempt_cash_confirmation', 'ck_customer_contract_technical_approval', 'ck_customer_contract_issued_hash',
                  'ck_customer_contract_signed_review', 'ck_customer_contract_technical_review_status') ORDER BY conname;
SELECT tgname, tgenabled FROM pg_trigger WHERE tgname = 'trg_customer_contract_payment_plan_transition';
SELECT pg_get_functiondef('ss_payment_plan_contract_transition'::regproc) LIKE '%contract_in_app_signature%' AS guard_already_accepts_in_app_signatures;

-- 6. Sanity: every PAID cash attempt has its confirmer and reference (the relaxed V4 rule still requires both) — expected 0.
SELECT count(*) AS paid_cash_without_confirmer_or_reference
FROM payment_attempt WHERE provider = 'CASH' AND status = 'PAID' AND (confirmed_by_user_id IS NULL OR provider_reference IS NULL);

-- 7. In-flight in-app signatures that V4 continues (customer signed, company not yet).
SELECT c.id, c.contract_number, c.status, c.technical_review_status
FROM customer_contract c
WHERE EXISTS (SELECT 1 FROM contract_in_app_signature g WHERE g.contract_id = c.id AND g.party = 'CUSTOMER' AND g.status = 'VALID' AND g.signing_session = c.signing_session)
  AND NOT EXISTS (SELECT 1 FROM contract_in_app_signature g WHERE g.contract_id = c.id AND g.party = 'COMPANY' AND g.status = 'VALID');

ROLLBACK;
