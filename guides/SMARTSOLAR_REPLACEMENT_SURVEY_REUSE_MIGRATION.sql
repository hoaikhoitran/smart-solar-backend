-- =====================================================================================================================================================
-- SmartSolar: migration 20261221153405_ReplacementSurveyReuse, for manual execution in the Supabase SQL Editor.
--
-- What it does (on public.onsite_survey_report only, no data rewritten):
--   * appointment_id becomes nullable. Only a replacement purchase survey that reuses the original installation survey has no appointment, and a CHECK
--     enforces that (ck_onsite_survey_report_appointment_or_reuse).
--   * adds reused_from_report_id / reused_from_version (paired, version >= 1, never self) with an index and fk_onsite_survey_report_reused_from.
--   * restores fk_onsite_survey_report_survey_request (survey_request_id -> survey_request.id, ON DELETE RESTRICT).
-- Backward compatible with the API version that is live now: existing rows keep their appointment, and older code never writes the new columns.
--
-- Generated with `dotnet ef migrations script 20261218075528_OnSiteReplacementPurchaseOrigin 20261221153405_ReplacementSurveyReuse`. The statements
-- between the guard and COMMIT are that output, unchanged. The guard and the checks before and after it were added for manual execution.
--
-- How to run:
--   1. Run STEP 0 alone (select it, then Run) and check its results.
--   2. Run STEP 1 (the BEGIN ... COMMIT block). It applies everything or nothing: the guard aborts the transaction if the database is not at the expected
--      migration, the migration is already applied, or an existing report has no survey request. lock_timeout = 5s means it fails, and does not wait,
--      if the table is locked by live traffic; then run it again later.
--   3. Run STEP 2 and compare with the expected values.
-- The rollback is in a separate file (SMARTSOLAR_REPLACEMENT_SURVEY_REUSE_MIGRATION_ROLLBACK.sql), never in this one.
-- Validated on PostgreSQL 17: applied to a database migrated to 20261218075528 it gives the same schema as `dotnet ef database update`.
-- =====================================================================================================================================================


-- ----------------------------------------------------------------------------------------------------------------------- STEP 0: preflight (read-only)
-- Expected: latest = 20261218075528_OnSiteReplacementPurchaseOrigin, already_applied = 0, orphan_reports = 0, null_appointment = 0,
--           existing_objects = 0 rows.
SELECT max("MigrationId") AS latest,
       count(*) FILTER (WHERE "MigrationId" = '20261221153405_ReplacementSurveyReuse') AS already_applied
FROM "__EFMigrationsHistory";
SELECT count(*) AS orphan_reports
FROM public.onsite_survey_report r
WHERE NOT EXISTS (SELECT 1 FROM public.survey_request s WHERE s.id = r.survey_request_id);
SELECT count(*) AS reports, count(*) FILTER (WHERE appointment_id IS NULL) AS null_appointment FROM public.onsite_survey_report;
SELECT conname AS existing_objects FROM pg_constraint
WHERE conrelid = 'public.onsite_survey_report'::regclass AND conname LIKE ANY (ARRAY['fk_onsite_survey_report_survey_request', '%reuse%']);


-- --------------------------------------------------------------------------------------------------------------------- STEP 1: migration (one transaction)
START TRANSACTION;

DO $$
BEGIN
    IF (SELECT max("MigrationId") FROM "__EFMigrationsHistory") IS DISTINCT FROM '20261218075528_OnSiteReplacementPurchaseOrigin' THEN
        RAISE EXCEPTION 'Expected the database at 20261218075528_OnSiteReplacementPurchaseOrigin (latest is %); nothing was changed.',
            (SELECT max("MigrationId") FROM "__EFMigrationsHistory");
    END IF;
    IF EXISTS (SELECT 1 FROM public.onsite_survey_report r WHERE NOT EXISTS (SELECT 1 FROM public.survey_request s WHERE s.id = r.survey_request_id)) THEN
        RAISE EXCEPTION 'onsite_survey_report has rows without a survey request; fk_onsite_survey_report_survey_request cannot be added. Nothing was changed.';
    END IF;
END $$;

SET LOCAL lock_timeout = '5s';

ALTER TABLE onsite_survey_report ALTER COLUMN appointment_id DROP NOT NULL;

ALTER TABLE onsite_survey_report ADD reused_from_report_id uuid;

ALTER TABLE onsite_survey_report ADD reused_from_version integer;

CREATE INDEX ix_onsite_survey_report_reused_from ON onsite_survey_report (reused_from_report_id);

ALTER TABLE onsite_survey_report ADD CONSTRAINT ck_onsite_survey_report_appointment_or_reuse CHECK (appointment_id IS NOT NULL OR (reused_from_report_id IS NOT NULL AND status = 'COMPLETED'));

ALTER TABLE onsite_survey_report ADD CONSTRAINT ck_onsite_survey_report_reuse_not_self CHECK (reused_from_report_id IS NULL OR reused_from_report_id <> id);

ALTER TABLE onsite_survey_report ADD CONSTRAINT ck_onsite_survey_report_reuse_paired CHECK ((reused_from_report_id IS NULL) = (reused_from_version IS NULL));

ALTER TABLE onsite_survey_report ADD CONSTRAINT ck_onsite_survey_report_reuse_version CHECK (reused_from_version IS NULL OR reused_from_version >= 1);

ALTER TABLE onsite_survey_report ADD CONSTRAINT fk_onsite_survey_report_reused_from FOREIGN KEY (reused_from_report_id) REFERENCES onsite_survey_report (id) ON DELETE RESTRICT;

ALTER TABLE public.onsite_survey_report ADD CONSTRAINT fk_onsite_survey_report_survey_request
    FOREIGN KEY (survey_request_id) REFERENCES public.survey_request (id) ON DELETE RESTRICT;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261221153405_ReplacementSurveyReuse', '8.0.34');

COMMIT;


-- -------------------------------------------------------------------------------------------------------------------- STEP 2: verification (read-only)
-- Expected: latest = 20261221153405_ReplacementSurveyReuse; appointment_id is_nullable = YES; two new columns (uuid, integer);
--           six constraints, each convalidated = true; the index; public FK count = previous count + 2 (308 -> 310 on Supabase on 2026-12-22,
--           including four knowledge_chunk* FKs that the EF migrations do not manage).
SELECT max("MigrationId") AS latest FROM "__EFMigrationsHistory";
SELECT column_name, data_type, is_nullable FROM information_schema.columns
WHERE table_schema = 'public' AND table_name = 'onsite_survey_report' AND column_name IN ('appointment_id', 'reused_from_report_id', 'reused_from_version')
ORDER BY column_name;
SELECT conname, convalidated, pg_get_constraintdef(oid) AS definition FROM pg_constraint
WHERE conrelid = 'public.onsite_survey_report'::regclass AND conname IN ('fk_onsite_survey_report_survey_request', 'fk_onsite_survey_report_reused_from',
    'ck_onsite_survey_report_appointment_or_reuse', 'ck_onsite_survey_report_reuse_not_self', 'ck_onsite_survey_report_reuse_paired',
    'ck_onsite_survey_report_reuse_version')
ORDER BY conname;
SELECT indexname FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'ix_onsite_survey_report_reused_from';
SELECT count(*) AS public_fk_count FROM pg_constraint c JOIN pg_namespace n ON n.oid = c.connamespace WHERE n.nspname = 'public' AND c.contype = 'f';
