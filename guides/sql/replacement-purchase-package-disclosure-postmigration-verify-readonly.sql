-- SmartSolar — paid replacement as a new contract (Flow 2), package disclosure for off-site equipment: POST-MIGRATION verification (read-only).
-- Migration: 20261212150027_ReplacementPurchaseAndPackageDisclosure.
-- Every statement is a SELECT inside a READ ONLY transaction that is rolled back: nothing can be written.
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/replacement-purchase-package-disclosure-postmigration-verify-readonly.sql

BEGIN TRANSACTION READ ONLY;

-- 1. The migration is recorded.
SELECT EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') AS applied;

-- 2. New survey_request columns (expect 2 rows) and the acknowledgement table (expect 15 columns).
SELECT column_name, data_type, is_nullable FROM information_schema.columns
WHERE table_schema = 'public' AND table_name = 'survey_request' AND column_name IN ('origin_service_request_id', 'origin_pickup_item_id') ORDER BY column_name;
SELECT count(*) AS acknowledgement_columns FROM information_schema.columns
WHERE table_schema = 'public' AND table_name = 'service_package_disclosure_acknowledgement';

-- 3. Constraints and indexes (expect 9 constraint rows, 3 index rows).
SELECT conrelid::regclass AS table_name, conname FROM pg_constraint
WHERE conname IN ('ck_survey_request_source', 'ck_survey_request_replacement_origin', 'fk_survey_request_origin_service_request',
                  'fk_survey_request_origin_pickup_item', 'ck_package_disclosure_ack_customer', 'ck_package_disclosure_ack_hash',
                  'ck_package_disclosure_ack_channel', 'ck_package_disclosure_ack_consumed', 'ck_package_disclosure_ack_expiry')
ORDER BY conname;
SELECT indexname FROM pg_indexes
WHERE schemaname = 'public' AND indexname IN ('ux_survey_request_open_replacement_purchase', 'ix_package_disclosure_ack_contract', 'ux_package_disclosure_ack_attempt')
ORDER BY indexname;

-- 4. Nothing was invented: no replacement purchase and no acknowledgement exists right after the migration (both 0; later rows only from real actions).
SELECT
    (SELECT count(*) FROM survey_request WHERE source = 'REPLACEMENT_PURCHASE' OR origin_pickup_item_id IS NOT NULL) AS replacement_purchases,
    (SELECT count(*) FROM service_package_disclosure_acknowledgement)                                                AS acknowledgements;

-- 5. Unchanged history (compare with the preflight): survey requests, contracts, subscriptions and signing snapshots are not modified by this migration.
SELECT source, status, count(*) AS requests FROM survey_request GROUP BY source, status ORDER BY source, status;
SELECT status, count(*) AS contracts FROM customer_contract GROUP BY status ORDER BY status;
SELECT kind, status, count(*) AS terms FROM service_subscription GROUP BY kind, status ORDER BY kind, status;
SELECT count(*) AS signing_snapshots FROM contract_signing_snapshot;

ROLLBACK;
