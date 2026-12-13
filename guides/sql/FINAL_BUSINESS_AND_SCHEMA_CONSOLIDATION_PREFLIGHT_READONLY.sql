-- =====================================================================================================================================
-- SmartSolar — FinalBusinessAndSchemaConsolidation (20261213184650) — PRODUCTION PREFLIGHT, READ-ONLY (2026-12-14)
-- Run on a restored backup or on production with a read-only role. Everything runs inside a READ ONLY transaction: no write is possible.
-- Purpose: measure what the deployment script would delete and which in-flight data the new business touches. Nothing here changes data.
-- =====================================================================================================================================
BEGIN TRANSACTION READ ONLY;

-- 1. Migration state. EXPECTED: 20261212194100_FinalSchemaCleanup present. 20261213142632_RemoveCorporateCustomerFields and
--    20261213184650_FinalBusinessAndSchemaConsolidation absent before deployment (the deployment script applies only what is missing).
SELECT "MigrationId" FROM "__EFMigrationsHistory" WHERE "MigrationId" >= '20261212194100' ORDER BY "MigrationId";

-- 2. DATA LOSS of this migration: every row of the two administrative tables below is dropped (Down re-creates them EMPTY).
--    EXPECTED: administrative_legacy_commune_map = 493 (dataset vn-2025-07-01-hcm-79) or 0; administrative_catalog_import = number of import runs.
SELECT 'administrative_legacy_commune_map' AS table_name, (SELECT count(*) FROM administrative_legacy_commune_map) AS row_count
UNION ALL SELECT 'administrative_catalog_import', (SELECT count(*) FROM administrative_catalog_import);
SELECT dataset_key, status, applied_at, applied_by, source_sha256 FROM administrative_catalog_import ORDER BY applied_at NULLS LAST;

-- 3. Nothing outside the two tables may depend on them. EXPECTED: 0 rows (the only FK is legacy_map → administrative_commune, dropped with the table).
SELECT con.conname, con.conrelid::regclass AS referencing_table, con.confrelid::regclass AS referenced_table
FROM pg_constraint con
WHERE con.contype = 'f' AND con.confrelid IN ('administrative_legacy_commune_map'::regclass, 'administrative_catalog_import'::regclass);
SELECT DISTINCT v.relname AS dependent_view
FROM pg_depend d JOIN pg_rewrite r ON r.oid = d.objid JOIN pg_class v ON v.oid = r.ev_class
WHERE d.refobjid IN ('administrative_legacy_commune_map'::regclass, 'administrative_catalog_import'::regclass) AND v.oid <> d.refobjid;

-- 4. Kept administrative data (must be unchanged after deployment). EXPECTED: provinces ≥ 1 (79), communes 168 for province 79 (113 wards,
--    54 communes, 1 special zone), zones / memberships as today. Keep these numbers to compare with the verification script.
SELECT (SELECT count(*) FROM administrative_province) AS provinces, (SELECT count(*) FROM administrative_commune) AS communes,
       (SELECT count(*) FROM administrative_commune WHERE valid_to IS NULL) AS active_communes, (SELECT count(*) FROM operational_zone) AS zones,
       (SELECT count(*) FROM operational_zone_commune) AS zone_communes, (SELECT count(*) FROM technician_zone_membership) AS memberships,
       (SELECT count(*) FROM property_site) AS property_sites;

-- 5. Property sites whose commune is no longer in force (the legacy lookup that helped re-select them is removed). EXPECTED: 0; any row is
--    existing data that stays readable but cannot be saved again without choosing a current commune.
SELECT ps.id, ps.province_code, ps.commune_code
FROM property_site ps JOIN administrative_commune c ON c.code = ps.commune_code
WHERE c.valid_to IS NOT NULL AND c.valid_to <= (now() AT TIME ZONE 'Asia/Ho_Chi_Minh')::date;

-- 6. Disaster claims waiting for the removed Manager decision. They are NOT approved by the migration: the application re-evaluates them by
--    the contractual rules (paid term, incident date, waiting period, type, panel allocation, visit evidence) at the next entitlement
--    evaluation (POST /api/manager/after-sales/requests/{id}/entitlement-evaluation or the technician's). has_visit_evidence = false stays pending.
SELECT c.id, c.request_id, c.status, c.disaster_type, c.incident_occurred_at, c.subscription_id, c.support_reserved, c.support_consumed,
       EXISTS (SELECT 1 FROM service_evidence e WHERE e.request_id = c.request_id AND e.visit_id IS NOT NULL) AS has_visit_evidence
FROM disaster_claim c WHERE c.status IN ('SUBMITTED', 'RECONSIDERATION_REQUESTED') ORDER BY c.created_at;
SELECT status, count(*) AS claims, sum(support_reserved) AS reserved, sum(support_consumed) AS consumed FROM disaster_claim GROUP BY status ORDER BY status;

-- 7. B2C (only when 20261213142632_RemoveCorporateCustomerFields is not applied yet; the column check avoids an error after it).
SELECT count(*) FILTER (WHERE column_name IN ('company_name', 'customer_type', 'tax_code')) AS corporate_columns_present
FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'customer';

ROLLBACK;
