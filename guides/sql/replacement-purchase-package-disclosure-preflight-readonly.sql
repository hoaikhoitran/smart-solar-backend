-- SmartSolar — paid replacement as a new contract (Flow 2), package disclosure for off-site equipment, contract wording: production PREFLIGHT (read-only).
-- Migration: 20261212150027_ReplacementPurchaseAndPackageDisclosure (after 20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity).
-- Every statement is a SELECT inside a READ ONLY transaction that is rolled back: nothing can be written.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/replacement-purchase-package-disclosure-preflight-readonly.sql

BEGIN TRANSACTION READ ONLY;

-- 1. Migration history: 20261212125321_… must be the latest applied; this migration must not be applied yet.
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 5;
SELECT
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') AS predecessor_applied,
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure')         AS this_migration_applied;

-- 2. Survey request sources (the new value REPLACEMENT_PURCHASE is added; existing rows are unchanged).
SELECT source, status, count(*) AS requests FROM survey_request GROUP BY source, status ORDER BY source, status;

-- 3. Chargeable replacement proposals of the retired flow (POST …/chargeable-replacement → 410 after deploy). Existing ones stay valid: their quotation,
--    payment and PURCHASED approval are unchanged. REPORT those still open (not paid) — the Manager / customer completes or declines them as before.
SELECT p.id AS pickup_item_id, sr.request_number, p.original_serial_number, si.status AS proposal_item_status, si.coverage, p.replacement_serial_number IS NOT NULL AS approved
FROM equipment_pickup_item p
JOIN equipment_pickup_receipt r ON r.id = p.receipt_id
JOIN service_request sr ON sr.id = r.request_id
JOIN service_item si ON si.id = p.replacement_service_item_id
WHERE p.replacement_service_item_id IS NOT NULL
ORDER BY si.status, sr.request_number;

-- 4. Devices returned / being returned unrepaired: candidates for a paid replacement purchase (new contract) from the return visit.
SELECT p.status, count(*) AS devices
FROM equipment_pickup_item p
WHERE p.repair_outcome = 'NOT_REPAIRED' AND p.unrepaired_return_authorized_at IS NOT NULL AND p.replacement_serial_number IS NULL
GROUP BY p.status;

-- 5. Off-site panels and package eligibility after deploy: UNDER_REPAIR without a final outcome → eligible WITH the customer's disclosure acknowledgement;
--    NOT_REPAIRED / REPLACED_BY_MANUFACTURER → excluded from new purchases. Existing subscriptions and allocations are not changed.
SELECT CASE WHEN p.repair_outcome IN ('NOT_REPAIRED', 'REPLACED_BY_MANUFACTURER') THEN 'EXCLUDED_FINAL_OUTCOME' ELSE 'ELIGIBLE_WITH_DISCLOSURE' END AS package_rule,
       r.status AS receipt_status, count(*) AS panels
FROM equipment_pickup_item p
JOIN equipment_pickup_receipt r ON r.id = p.receipt_id
JOIN installed_asset a ON a.id = p.asset_id
WHERE p.status = 'UNDER_REPAIR' AND r.status <> 'CANCELLED' AND a.asset_type = 'PANEL'
GROUP BY 1, 2 ORDER BY 1, 2;
-- 5a. Package orders waiting for payment that already cover an off-site panel (created before the disclosure rule; untouched — REPORT).
SELECT s.id AS subscription_id, s.kind, s.status, al.installed_asset_id
FROM service_subscription s
JOIN service_coverage_allocation al ON al.subscription_id = s.id
JOIN equipment_pickup_item p ON p.asset_id = al.installed_asset_id AND p.status = 'UNDER_REPAIR'
WHERE s.status = 'AWAITING_PAYMENT';

-- 6. Contract payment wording. New contracts get the corrected clauses; nothing stored is rewritten by the migration.
-- 6a. Unsigned 30/70 drafts with the old wording: corrected automatically when the technician finalizes them (again) — no action needed.
SELECT c.contract_number, c.status, c.technical_review_status
FROM customer_contract c
WHERE c.payment_plan IS NOT NULL AND c.status = 'DRAFT' AND c.terms LIKE '%trước khi ký hợp đồng giấy%'
  AND NOT EXISTS (SELECT 1 FROM contract_in_app_signature s WHERE s.contract_id = c.id AND s.status = 'VALID')
ORDER BY c.contract_number;
-- 6b. REPORT — signed by the customer (frozen content, awaiting the Manager) with the old wording: NOT changed. If it must be corrected, the Manager
--     rejects with a reason (existing correction flow) and the technician finalizes again.
SELECT c.contract_number, c.status, c.technical_review_status
FROM customer_contract c
WHERE c.payment_plan IS NOT NULL AND c.status = 'DRAFT' AND c.terms LIKE '%trước khi ký hợp đồng giấy%'
  AND EXISTS (SELECT 1 FROM contract_in_app_signature s WHERE s.contract_id = c.id AND s.status = 'VALID')
ORDER BY c.contract_number;
-- 6c. REPORT — signed / paid contracts with the old wording (historical, never changed; their finalized PDFs stay as stored).
SELECT c.status, count(*) AS contracts
FROM customer_contract c
WHERE c.payment_plan IS NOT NULL AND c.status <> 'DRAFT' AND c.terms LIKE '%trước khi ký hợp đồng giấy%'
GROUP BY c.status ORDER BY c.status;

-- 7. Constraint pre-check: no existing survey request uses the new source or origin columns (both must be 0 — the columns do not exist yet, so only the
--    source check matters).
SELECT count(*) AS unexpected_sources FROM survey_request WHERE source NOT IN ('PRE_SURVEY', 'DIRECT_BOOKING');

ROLLBACK;
