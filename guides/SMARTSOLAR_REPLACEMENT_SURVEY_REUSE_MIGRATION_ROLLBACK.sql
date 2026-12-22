-- =====================================================================================================================================================
-- SmartSolar: ROLLBACK of migration 20261221153405_ReplacementSurveyReuse (its Down), for manual execution in the Supabase SQL Editor.
-- Only if the release is withdrawn, and only after the API that needs this schema has been rolled back.
--
-- Generated with `dotnet ef migrations script 20261221153405_ReplacementSurveyReuse 20261218075528_OnSiteReplacementPurchaseOrigin`; only the guard below
-- was added. It refuses (and changes nothing) when a replacement purchase survey without an appointment exists, because the previous schema cannot
-- represent it. Such rows are never deleted or rewritten by this script.
-- Validated on PostgreSQL 17: it restores the schema exactly as it was at 20261218075528.
-- =====================================================================================================================================================

START TRANSACTION;

DO $$
BEGIN
    IF (SELECT max("MigrationId") FROM "__EFMigrationsHistory") IS DISTINCT FROM '20261221153405_ReplacementSurveyReuse' THEN
        RAISE EXCEPTION 'Expected the database at 20261221153405_ReplacementSurveyReuse (latest is %); nothing was changed.',
            (SELECT max("MigrationId") FROM "__EFMigrationsHistory");
    END IF;
END $$;

SET LOCAL lock_timeout = '5s';
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM public.onsite_survey_report WHERE appointment_id IS NULL) THEN
        RAISE EXCEPTION 'onsite_survey_report holds replacement purchase surveys without an appointment; the previous schema cannot represent them.';
    END IF;
END $$;
ALTER TABLE public.onsite_survey_report DROP CONSTRAINT IF EXISTS fk_onsite_survey_report_survey_request;

ALTER TABLE onsite_survey_report DROP CONSTRAINT fk_onsite_survey_report_reused_from;

DROP INDEX ix_onsite_survey_report_reused_from;

ALTER TABLE onsite_survey_report DROP CONSTRAINT ck_onsite_survey_report_appointment_or_reuse;

ALTER TABLE onsite_survey_report DROP CONSTRAINT ck_onsite_survey_report_reuse_not_self;

ALTER TABLE onsite_survey_report DROP CONSTRAINT ck_onsite_survey_report_reuse_paired;

ALTER TABLE onsite_survey_report DROP CONSTRAINT ck_onsite_survey_report_reuse_version;

ALTER TABLE onsite_survey_report DROP COLUMN reused_from_report_id;

ALTER TABLE onsite_survey_report DROP COLUMN reused_from_version;

ALTER TABLE onsite_survey_report ALTER COLUMN appointment_id SET NOT NULL;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261221153405_ReplacementSurveyReuse';

COMMIT;
