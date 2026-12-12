-- SmartSolar — independent replacement policy, technician off-site pickup / return booking, per-panel package quantity: production PREFLIGHT (read-only).
-- Migration: 20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity (after 20261212060559_SimplifiedInstallationStartAndNoRefund).
-- Every statement is a SELECT inside a READ ONLY transaction that is rolled back: nothing can be written.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/warranty-replacement-offsite-return-package-quantity-preflight-readonly.sql

BEGIN TRANSACTION READ ONLY;

-- 1. Migration history: 20261212060559_… must be the latest applied; this migration must not be applied yet.
SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 5;
SELECT
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund')            AS predecessor_applied,
    EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity')   AS this_migration_applied;

-- 2. Warranty policies and contract snapshots: every existing row becomes replacement_terms_model = LEGACY_REMEDY_SCOPE (column default). Contracts signed
--    under them KEEP the previous free-replacement right (warranty coverage whose remedy scope lists REPLACEMENT); nothing is invented (no replacement period,
--    no replacement-eligible fault) and no signed snapshot is modified. Policy versions created or edited after deploy use the INDEPENDENT model.
SELECT category, status, count(*) AS policies FROM warranty_policy GROUP BY category, status ORDER BY category, status;
SELECT category, status, count(*) AS contract_lines, count(DISTINCT contract_id) AS contracts
FROM contract_warranty_item GROUP BY category, status ORDER BY category, status;
-- 2a. MANUFACTURER policies whose remedy scope lists REPLACEMENT: their contracts keep the previous free-replacement right. An Admin who creates a new version
--     must give it a replacement period + replacement-eligible faults, or drop REPLACEMENT to grant none (REPORT to the business owner).
SELECT id, policy_key, version, status, duration_months, remedy_scope, source_reference
FROM warranty_policy WHERE category = 'MANUFACTURER' AND remedy_scope LIKE '%REPLACEMENT%' ORDER BY policy_key, version;

-- 3. Off-site devices in flight (UNDER_REPAIR on an acknowledged receipt), by state.
SELECT p.repair_outcome,
       (p.replacement_serial_number IS NOT NULL)          AS replacement_approved,
       (p.unrepaired_return_authorized_at IS NOT NULL)    AS unrepaired_return_authorized,
       (p.replacement_service_item_id IS NOT NULL)        AS chargeable_replacement_proposed,
       count(*) AS devices
FROM equipment_pickup_item p JOIN equipment_pickup_receipt r ON r.id = p.receipt_id
WHERE p.status = 'UNDER_REPAIR' AND r.status = 'CONFIRMED'
GROUP BY 1, 2, 3, 4 ORDER BY 1 NULLS FIRST, 2, 3, 4;
-- 3a. REPORT — failed repairs that were in the retired AUTOMATIC replacement handling (NOT_REPAIRED, no replacement approved, no unrepaired return).
--     After deploy they are NOT started automatically any more: a Manager approves the device (free when the contract's previous rule entitles it — warranty
--     coverage with REPLACEMENT in the remedy scope; shown as AWAITING_REPLACEMENT_DEVICE), or proposes a chargeable replacement / unrepaired return.
SELECT p.id AS pickup_item_id, sr.request_number, p.original_serial_number, p.original_manufacturer, p.original_model, si.coverage, si.status AS item_status,
       p.replacement_required_at, p.replacement_service_item_id, p.financial_resolution_status
FROM equipment_pickup_item p
JOIN equipment_pickup_receipt r ON r.id = p.receipt_id
JOIN service_request sr ON sr.id = r.request_id
LEFT JOIN service_item si ON si.id = p.service_item_id
WHERE p.status = 'UNDER_REPAIR' AND p.repair_outcome = 'NOT_REPAIRED' AND p.replacement_serial_number IS NULL AND p.unrepaired_return_authorized_at IS NULL
ORDER BY p.updated_at;
-- 3b. Devices the migration marks READY TO RETURN (return already decided before customer booking existed, acknowledged receipt). Without an open visit
--     (3c) the customer books their return in the app after deploy (staff cannot schedule a visit whose only work is an unbooked return).
SELECT p.repair_outcome, count(*) AS devices_marked_ready
FROM equipment_pickup_item p JOIN equipment_pickup_receipt r ON r.id = p.receipt_id AND r.status = 'CONFIRMED'
WHERE p.status = 'UNDER_REPAIR'
  AND ((p.repair_outcome = 'REPAIRED' AND p.received_back_at IS NOT NULL)
       OR (p.repair_outcome = 'REPLACED_BY_MANUFACTURER' AND p.replacement_approved_at IS NOT NULL)
       OR (p.repair_outcome = 'NOT_REPAIRED' AND p.unrepaired_return_authorized_at IS NOT NULL))
GROUP BY p.repair_outcome ORDER BY p.repair_outcome;
-- 3c. Scheduled / started repair or rework visits of requests with ready devices: kept unchanged and recorded as those devices' return appointment
--     (return_booking_id = visit id), so the customer is not asked to book again. Devices of such requests that are NOT ready stay unbooked.
SELECT sr.request_number, v.id AS visit_id, v.purpose, v.status, v.starts_at, count(p.id) AS ready_devices_linked
FROM service_visit v
JOIN service_request sr ON sr.id = v.request_id
JOIN equipment_pickup_receipt r ON r.request_id = sr.id AND r.status = 'CONFIRMED'
JOIN equipment_pickup_item p ON p.receipt_id = r.id AND p.status = 'UNDER_REPAIR'
WHERE v.status IN ('SCHEDULED', 'IN_PROGRESS') AND v.purpose IN ('REPAIR', 'REWORK')
  AND ((p.repair_outcome = 'REPAIRED' AND p.received_back_at IS NOT NULL)
       OR (p.repair_outcome = 'REPLACED_BY_MANUFACTURER' AND p.replacement_approved_at IS NOT NULL)
       OR (p.repair_outcome = 'NOT_REPAIRED' AND p.unrepaired_return_authorized_at IS NOT NULL))
GROUP BY sr.request_number, v.id, v.purpose, v.status, v.starts_at
ORDER BY v.starts_at;
-- 3d. Requests with MORE than one open repair / rework visit (the backfill links the ready devices to the latest one only): REPORT, check manually.
SELECT request_id, count(*) AS open_visits FROM service_visit
WHERE status IN ('SCHEDULED', 'IN_PROGRESS') AND purpose IN ('REPAIR', 'REWORK') GROUP BY request_id HAVING count(*) > 1;

-- 4. Devices the migration marks NON-OPERATIONAL (latest off-site outcome = handed back unrepaired, still ACTIVE, no DONE item on the device since):
--    excluded from per-panel package sales afterwards.
SELECT a.id AS asset_id, a.asset_type, a.manufacturer, a.model, a.serial_number, p.reinstalled_at AS returned_at, left(p.unrepaired_return_reason, 120) AS reason
FROM installed_asset a
JOIN LATERAL (SELECT * FROM equipment_pickup_item x WHERE x.asset_id = a.id AND x.status IN ('RETURNED', 'REPLACED') ORDER BY x.updated_at DESC LIMIT 1) p ON true
WHERE a.status = 'ACTIVE' AND p.status = 'RETURNED' AND p.unrepaired_return_authorized_at IS NOT NULL AND p.reinstalled_at IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM service_item si WHERE si.asset_id = a.id AND si.status = 'DONE' AND si.updated_at > p.reinstalled_at);
-- 4a. Requests whose only work was an unrepaired return and that ended CANCELLED under the old rule (history: not changed by the migration).
SELECT sr.request_number, sr.status, sr.outcome, sr.updated_at
FROM service_request sr
WHERE sr.status = 'CANCELLED'
  AND EXISTS (SELECT 1 FROM equipment_pickup_receipt r JOIN equipment_pickup_item p ON p.receipt_id = r.id
              WHERE r.request_id = sr.id AND p.status = 'RETURNED' AND p.unrepaired_return_authorized_at IS NOT NULL);

-- 5. On-site free replacements already decided (MANUFACTURER_WARRANTY + REPLACEMENT, authorized, not done): they keep their decision. New decisions of this
--    kind keep the previous rule on legacy contracts and need the replacement eligibility on INDEPENDENT contracts (REPORT).
SELECT sr.request_number, si.id AS item_id, si.status, si.coverage, si.repair_method, si.repair_method_approved_at
FROM service_item si JOIN service_request sr ON sr.id = si.request_id
WHERE si.coverage = 'MANUFACTURER_WARRANTY' AND si.repair_method = 'REPLACEMENT' AND si.status IN ('AUTHORIZED', 'QUOTED', 'OPEN');

-- 6. Per-panel package terms: unchanged. Partial coverage of a count-based lot is refused for NEW purchases only (identify the panels first; a renewal keeps
--    its allocation); existing allocations stay as they are (REPORT).
SELECT s.kind, s.status, count(DISTINCT s.id) AS terms, sum(al.unit_count) AS units
FROM service_subscription s JOIN service_coverage_allocation al ON al.subscription_id = s.id
WHERE s.coverage_scope = 'PANEL' AND al.ended_at IS NULL
GROUP BY s.kind, s.status ORDER BY s.kind, s.status;
SELECT s.id AS subscription_id, s.kind, s.status, al.installed_asset_id, al.unit_count, a.quantity AS lot_quantity
FROM service_coverage_allocation al
JOIN service_subscription s ON s.id = al.subscription_id
JOIN installed_asset a ON a.id = al.installed_asset_id
WHERE al.ended_at IS NULL AND a.serial_number IS NULL AND al.unit_count < a.quantity;
-- 6a. Package orders waiting for payment (their allocations are revalidated only when a NEW payment attempt is created; existing attempts are untouched).
SELECT kind, count(*) AS awaiting_payment, sum(price) AS amount FROM service_subscription WHERE status = 'AWAITING_PAYMENT' GROUP BY kind ORDER BY kind;

-- 6b. Off-site pickups of items that do not name a device (allowed before; new pickups need the item's device) — REPORT, nothing changes for them.
SELECT p.id AS pickup_item_id, p.status, si.id AS item_id FROM equipment_pickup_item p JOIN service_item si ON si.id = p.service_item_id
WHERE si.asset_id IS NULL AND p.status = 'UNDER_REPAIR';

-- 7. Constraint pre-check: every existing row satisfies the replaced / new CHECK constraints (all counts must be 0).
SELECT
    (SELECT count(*) FROM equipment_pickup_item WHERE repair_outcome = 'NOT_REPAIRED' AND (outcome_evidence_id IS NULL OR original_disposition IS NULL))
        AS violates_not_repaired,
    (SELECT count(*) FROM equipment_pickup_item WHERE status IN ('RETURNED', 'REPLACED')
        AND NOT (returned_serial_number IS NOT NULL AND return_visit_id IS NOT NULL AND return_photo_evidence_id IS NOT NULL
                 AND return_serial_label_evidence_id IS NOT NULL AND returned_by_user_id IS NOT NULL
                 AND (reinstalled_at IS NOT NULL OR unrepaired_return_authorized_at IS NOT NULL) AND repair_outcome IS NOT NULL))
        AS violates_returned,
    (SELECT count(*) FROM service_item_fact_confirmation WHERE fact NOT IN ('CONDITIONS', 'EXCLUSIONS', 'EVIDENCE')) AS unexpected_facts;

ROLLBACK;
