-- Persistent PVGIS caching (pvgis_dataset_snapshot): pre-migration checks, post-deployment verification, storage monitoring.
-- Every section is read-only. Order: section 1 -> migration SQL -> deploy the API image -> section 2 -> section 3 periodically.
-- Rollback: redeploy the previous API image tag (API_IMAGE_TAG); an older image ignores the table and stays ready. Drop the table
-- (..._MIGRATION_ROLLBACK.sql) only if it must go; that loses cached datasets, never business data.

-- ============================================================ 1. Pre-migration (expect: latest = 20261221153405_ReplacementSurveyReuse, no table)
BEGIN TRANSACTION READ ONLY;
SELECT max("MigrationId") AS latest_migration, count(*) AS migrations,
       count(*) FILTER (WHERE "MigrationId" = '20261221153405_ReplacementSurveyReuse') AS survey_reuse_applied,
       count(*) FILTER (WHERE "MigrationId" = '20261223050015_PvgisDatasetSnapshot') AS pvgis_applied
FROM "__EFMigrationsHistory";
SELECT to_regclass('public.pvgis_dataset_snapshot') AS pvgis_table, to_regclass('public.regional_baseline_snapshot') AS obsolete_design_table;
-- 20261221153405 objects (all 6 constraints and the index expected).
SELECT count(*) AS survey_reuse_constraints FROM pg_constraint WHERE conrelid = 'public.onsite_survey_report'::regclass
  AND conname IN ('ck_onsite_survey_report_appointment_or_reuse', 'ck_onsite_survey_report_reuse_not_self', 'ck_onsite_survey_report_reuse_paired',
                  'ck_onsite_survey_report_reuse_version', 'fk_onsite_survey_report_reused_from', 'fk_onsite_survey_report_survey_request');
SELECT count(*) AS survey_reuse_index FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'ix_onsite_survey_report_reused_from';
SELECT pg_size_pretty(pg_database_size(current_database())) AS database_size;
ROLLBACK;

-- ============================================================ 2. Post-deployment (expect: migration row, table + 2 checks, warm-up rows)
BEGIN TRANSACTION READ ONLY;
SELECT "MigrationId" FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261223050015_PvgisDatasetSnapshot';
SELECT conname FROM pg_constraint WHERE conrelid = 'public.pvgis_dataset_snapshot'::regclass ORDER BY conname;
-- A few minutes after start: the warm-up stores the configured preload configurations (appsettings: 14 %, 10°, 180°, building and free),
-- i.e. 2 REGIONAL_PV rows and 52 PVCALC rows (26 samples x 2 mounting places). Log line: "Regional PVGIS baseline preload: 2/2 configurations complete."
SELECT kind, count(*) AS rows FROM pvgis_dataset_snapshot GROUP BY kind ORDER BY kind;
SELECT cache_key, stored_at FROM pvgis_dataset_snapshot WHERE kind = 'REGIONAL_PV' ORDER BY cache_key;
ROLLBACK;

-- ============================================================ 3. Storage monitoring by dataset kind (run periodically)
BEGIN TRANSACTION READ ONLY;
SELECT kind,
       count(*) AS rows,
       pg_size_pretty(sum(octet_length(payload))) AS compressed_payload,
       pg_size_pretty(avg(octet_length(payload))::bigint) AS avg_row_payload,
       min(stored_at) AS oldest, max(stored_at) AS newest,
       count(*) FILTER (WHERE stored_at < now() - interval '168 hours') AS past_freshness
FROM pvgis_dataset_snapshot GROUP BY kind ORDER BY kind;
SELECT pg_size_pretty(pg_total_relation_size('public.pvgis_dataset_snapshot')) AS table_total_incl_toast_and_index,
       pg_size_pretty(pg_database_size(current_database())) AS database_size;
ROLLBACK;
