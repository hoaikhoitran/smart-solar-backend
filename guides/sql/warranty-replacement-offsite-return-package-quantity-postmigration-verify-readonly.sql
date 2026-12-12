-- SmartSolar — independent replacement policy, technician off-site pickup / return booking, per-panel package quantity: POST-MIGRATION verification (read-only).
-- Migration: 20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity.
-- Every statement is a SELECT inside a READ ONLY transaction that is rolled back: nothing can be written.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/warranty-replacement-offsite-return-package-quantity-postmigration-verify-readonly.sql

BEGIN TRANSACTION READ ONLY;

-- 1. The migration is recorded.
SELECT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212125321_WarrantyReplacementOffSiteReturnPackageQuantity') AS applied;

-- 2. New columns (expect 20 rows).
SELECT table_name, column_name, data_type, is_nullable, column_default
FROM information_schema.columns
WHERE table_schema = 'public' AND (table_name, column_name) IN (
    ('warranty_policy', 'replacement_terms_model'), ('contract_warranty_item', 'replacement_terms_model'), ('equipment_pickup_item', 'return_booking_id'),
    ('warranty_policy', 'replacement_duration_months'), ('warranty_policy', 'replacement_conditions'), ('warranty_policy', 'replacement_exclusions'),
    ('warranty_policy_fault', 'replacement_eligible'),
    ('contract_warranty_item', 'replacement_duration_months'), ('contract_warranty_item', 'replacement_conditions'),
    ('contract_warranty_item', 'replacement_exclusions'),
    ('service_item', 'replacement_eligibility_result'), ('service_item', 'replacement_eligibility_json'), ('service_item', 'replacement_eligibility_evaluated_at'),
    ('equipment_pickup_item', 'return_ready_at'), ('equipment_pickup_item', 'return_booked_at'), ('equipment_pickup_item', 'return_preferred_starts_at'),
    ('equipment_pickup_item', 'handed_back_at'),
    ('installed_asset', 'non_operational_since'), ('installed_asset', 'non_operational_reason'),
    ('service_coverage_allocation', 'covered_serial_number'))
ORDER BY table_name, column_name;

-- 3. Constraints (expect 10 rows).
SELECT conrelid::regclass AS table_name, conname
FROM pg_constraint
WHERE conname IN ('ck_warranty_policy_replacement_model', 'ck_contract_warranty_item_replacement_model',
                  'ck_warranty_policy_replacement', 'ck_warranty_policy_fault_replacement', 'ck_contract_warranty_item_replacement',
                  'ck_service_item_fact_confirmation_fact', 'ck_service_item_fact_confirmation_outcome', 'ck_equipment_pickup_item_not_repaired',
                  'ck_equipment_pickup_item_returned', 'ck_equipment_pickup_item_return_booking')
ORDER BY conname;

-- 4. Legacy rights kept, nothing invented: every pre-existing policy / snapshot is LEGACY_REMEDY_SCOPE; no replacement terms or replacement-eligible faults
--    exist right after the migration (later rows only from Admin-created INDEPENDENT versions and contracts snapshotted from them).
SELECT replacement_terms_model, count(*) AS policies FROM warranty_policy GROUP BY replacement_terms_model;
SELECT replacement_terms_model, count(*) AS contract_lines FROM contract_warranty_item GROUP BY replacement_terms_model;
SELECT
    (SELECT count(*) FROM warranty_policy WHERE replacement_duration_months IS NOT NULL)           AS policies_with_replacement,
    (SELECT count(*) FROM warranty_policy_fault WHERE replacement_eligible)                       AS replacement_eligible_faults,
    (SELECT count(*) FROM contract_warranty_item WHERE replacement_duration_months IS NOT NULL)    AS contract_lines_with_replacement,
    (SELECT count(*) FROM service_item WHERE replacement_eligibility_result IS NOT NULL)           AS items_with_replacement_evaluation,
    (SELECT count(*) FROM service_coverage_allocation WHERE covered_serial_number IS NOT NULL)     AS allocations_with_serial_snapshot;

-- 5. Legacy back-fill of operational state (compare with the preflight 3b / 4).
SELECT repair_outcome, count(*) AS ready_to_return, count(return_booked_at) AS booked_on_existing_visit
FROM equipment_pickup_item WHERE status = 'UNDER_REPAIR' AND return_ready_at IS NOT NULL GROUP BY repair_outcome ORDER BY repair_outcome;
-- 5a. Right after the migration, every backfilled booking points at a visit of the same request (expect 0; later customer bookings have their own ids).
SELECT count(*) AS bookings_without_their_visit
FROM equipment_pickup_item p JOIN equipment_pickup_receipt r ON r.id = p.receipt_id
WHERE p.return_booking_id IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM service_visit v WHERE v.id = p.return_booking_id AND v.request_id = r.request_id);
SELECT count(*) AS returns_with_handed_back_at FROM equipment_pickup_item WHERE status IN ('RETURNED', 'REPLACED') AND handed_back_at IS NOT NULL;
SELECT count(*) AS returns_missing_handed_back_at FROM equipment_pickup_item WHERE status IN ('RETURNED', 'REPLACED') AND handed_back_at IS NULL;
SELECT count(*) AS non_operational_assets FROM installed_asset WHERE non_operational_since IS NOT NULL;

-- 6. Unchanged history (compare with the preflight): payments, subscriptions, allocations and contract snapshots are not modified by this migration.
SELECT status, count(*) AS attempts, sum(coalesce(amount_paid, 0)) AS amount_paid FROM payment_attempt GROUP BY status ORDER BY status;
SELECT kind, status, count(*) AS terms FROM service_subscription GROUP BY kind, status ORDER BY kind, status;
SELECT count(*) AS signing_snapshots FROM contract_signing_snapshot;

ROLLBACK;
