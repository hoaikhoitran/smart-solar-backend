-- =====================================================================================================================================
-- SmartSolar — FinalBusinessAndSchemaConsolidation — POST-MIGRATION VERIFICATION, READ-ONLY (2026-12-14). Every query states its EXPECTED result.
-- =====================================================================================================================================
BEGIN TRANSACTION READ ONLY;

-- 1. EXPECTED: both rows present.
SELECT "MigrationId" FROM "__EFMigrationsHistory"
WHERE "MigrationId" IN ('20261213142632_RemoveCorporateCustomerFields', '20261213184650_FinalBusinessAndSchemaConsolidation') ORDER BY 1;

-- 2. EXPECTED: removed_present = 0 (both administrative tables gone).
SELECT count(*) AS removed_present FROM information_schema.tables
WHERE table_schema = 'public' AND table_name IN ('administrative_legacy_commune_map', 'administrative_catalog_import');

-- 3. EXPECTED: kept_present = 5 and the counts equal preflight query 4.
SELECT count(*) AS kept_present FROM information_schema.tables WHERE table_schema = 'public'
  AND table_name IN ('administrative_province', 'administrative_commune', 'operational_zone', 'operational_zone_commune', 'technician_zone_membership');
SELECT (SELECT count(*) FROM administrative_province) AS provinces, (SELECT count(*) FROM administrative_commune) AS communes,
       (SELECT count(*) FROM administrative_commune WHERE valid_to IS NULL) AS active_communes, (SELECT count(*) FROM operational_zone) AS zones,
       (SELECT count(*) FROM operational_zone_commune) AS zone_communes, (SELECT count(*) FROM technician_zone_membership) AS memberships,
       (SELECT count(*) FROM property_site) AS property_sites;

-- 4. EXPECTED: 0 (no property site lost its province / commune link; the FKs to administrative_* are intact).
SELECT count(*) AS sites_with_unknown_commune FROM property_site ps
WHERE ps.commune_code IS NOT NULL AND NOT EXISTS (SELECT 1 FROM administrative_commune c WHERE c.code = ps.commune_code);

-- 5. EXPECTED: corporate_columns_present = 0 (B2C).
SELECT count(*) AS corporate_columns_present FROM information_schema.columns
WHERE table_schema = 'public' AND table_name = 'customer' AND column_name IN ('company_name', 'customer_type', 'tax_code');

-- 6. EXPECTED: identical to preflight query 6 (the migration changes no claim; statuses and support ledger untouched).
SELECT status, count(*) AS claims, sum(support_reserved) AS reserved, sum(support_consumed) AS consumed FROM disaster_claim GROUP BY status ORDER BY status;

-- 7. EXPECTED: total_tables = previous total − 2 (110 application tables + "__EFMigrationsHistory" on a database built only by the migrations).
SELECT count(*) AS total_tables FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE';

ROLLBACK;
