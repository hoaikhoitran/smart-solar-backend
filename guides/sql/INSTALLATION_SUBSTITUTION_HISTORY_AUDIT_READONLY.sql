-- SmartSolar — strict contracted equipment (owner decisions 2026-12-14): READ-ONLY audit.
-- Post-signing equipment substitution is removed and historical approvals are AUDIT-ONLY (Option B): every installation not yet accepted by the
-- customer must match the signed contract exactly, whatever was approved before. Completed installations are never re-validated.
-- Safety: every statement only reads; the transaction is READ ONLY and rolled back. Run on a restored backup or with a read-only account.

BEGIN TRANSACTION READ ONLY;

-- 1. Substitution records (audit history) by record status and installation status. Nothing here authorizes equipment any more.
SELECT s.status AS substitution_status, p.status AS installation_status, count(*) AS records
FROM installation_equipment_substitution s
JOIN installation_project p ON p.id = s.project_id
GROUP BY s.status, p.status
ORDER BY p.status, s.status;

-- 2. Open installations that relied on a historical approval: now BLOCKED at completion / acceptance until the installed equipment is corrected to the
--    contract (INSTALLATION_CONTRACTED_EQUIPMENT_MISMATCH). These need operational follow-up (install the contracted equipment, correct the registrations).
SELECT p.id AS project_id, p.status AS installation_status, s.id AS substitution_id, s.status, s.manager_approved_at,
       (SELECT string_agg(coalesce(i.name, i.product_type) || ': contracted ' || i.contracted_quantity || ', installed ' || i.installed_quantity, '; ')
          FROM installation_equipment_substitution_item i WHERE i.substitution_id = s.id) AS approved_differences
FROM installation_equipment_substitution s
JOIN installation_project p ON p.id = s.project_id
WHERE s.status IN ('CUSTOMER_APPROVAL_PENDING', 'APPROVED', 'INTERNALLY_APPROVED')
  AND p.status NOT IN ('COMPLETED', 'CANCELLED')
ORDER BY s.manager_approved_at;

-- 3. Open installations holding a tracked device of a product the signed quotation does not list (completion / acceptance refused until corrected).
SELECT a.project_id, p.status AS installation_status, a.id AS asset_id, a.asset_type, a.product_id, a.manufacturer, a.model, a.serial_number, a.quantity
FROM installed_asset a
JOIN installation_project p ON p.id = a.project_id
JOIN customer_contract c ON c.id = p.contract_id
WHERE a.service_request_id IS NULL
  AND a.asset_type IN ('PANEL', 'INVERTER', 'BATTERY', 'METER')
  AND p.status NOT IN ('COMPLETED', 'CANCELLED')
  AND EXISTS (SELECT 1 FROM quotation_line ql JOIN product pr ON pr.id = ql.product_id
               WHERE ql.quotation_id = c.quotation_id AND upper(btrim(pr.product_type)) IN ('SOLAR_PANEL', 'INVERTER', 'BATTERY', 'METER'))
  AND (a.product_id IS NULL
       OR NOT EXISTS (SELECT 1 FROM quotation_line ql WHERE ql.quotation_id = c.quotation_id AND ql.product_id = a.product_id))
ORDER BY a.project_id, a.asset_type;

-- 4. UNRESOLVED: open installations of historical contracts whose signed quotation has NO catalog equipment line (custom / legacy lines only). They are
--    not validated against the contract (there is nothing catalog-based to compare) and keep the historical "one panel and one inverter" completion rule.
--    No product mapping is fabricated and the signed contracts are not changed: report them to the owner.
SELECT p.id AS project_id, p.status AS installation_status, c.id AS contract_id, c.contract_number, c.status AS contract_status,
       (SELECT count(*) FROM quotation_line ql WHERE ql.quotation_id = c.quotation_id)                              AS quotation_lines,
       (SELECT count(*) FROM quotation_line ql WHERE ql.quotation_id = c.quotation_id AND ql.product_id IS NULL)   AS custom_lines
FROM installation_project p
JOIN customer_contract c ON c.id = p.contract_id
WHERE p.status NOT IN ('COMPLETED', 'CANCELLED')
  AND NOT EXISTS (SELECT 1 FROM quotation_line ql JOIN product pr ON pr.id = ql.product_id
                   WHERE ql.quotation_id = c.quotation_id AND upper(btrim(pr.product_type)) IN ('SOLAR_PANEL', 'INVERTER', 'BATTERY', 'METER'))
ORDER BY c.contract_number;

-- 5. Unsigned contracts whose quotation has no catalog equipment line: their finalization is now refused (CONTRACT_EQUIPMENT_REQUIRED) until the
--    quotation is revised through the technician cart. Signed contracts (SIGNED / PAID) are never re-validated.
SELECT c.id AS contract_id, c.contract_number, c.status, c.technical_review_status
FROM customer_contract c
WHERE c.status IN ('DRAFT', 'ISSUED', 'AWAITING_SIGNATURE', 'UNDER_REVIEW', 'SIGNATURE_REJECTED')
  AND NOT EXISTS (SELECT 1 FROM quotation_line ql JOIN product pr ON pr.id = ql.product_id
                   WHERE ql.quotation_id = c.quotation_id AND upper(btrim(pr.product_type)) IN ('SOLAR_PANEL', 'INVERTER', 'BATTERY', 'METER'))
ORDER BY c.contract_number;

ROLLBACK;
