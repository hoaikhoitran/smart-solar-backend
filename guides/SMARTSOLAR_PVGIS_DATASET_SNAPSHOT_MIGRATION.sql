-- Migration 20261223050015_PvgisDatasetSnapshot (EF-generated body; the guard and lock timeout are added for the manual run).
-- Additive: one standalone table, no foreign keys, no change to existing tables or data. Run the checks in
-- SMARTSOLAR_PVGIS_PERSISTENCE_DEPLOYMENT_CHECKS.sql (section 1) first. Rollback: SMARTSOLAR_PVGIS_DATASET_SNAPSHOT_MIGRATION_ROLLBACK.sql.
START TRANSACTION;

DO $$
BEGIN
    IF (SELECT max("MigrationId") FROM "__EFMigrationsHistory") IS DISTINCT FROM '20261221153405_ReplacementSurveyReuse' THEN
        RAISE EXCEPTION 'Expected the database at 20261221153405_ReplacementSurveyReuse (latest is %); nothing was changed.',
            (SELECT max("MigrationId") FROM "__EFMigrationsHistory");
    END IF;
    IF to_regclass('public.pvgis_dataset_snapshot') IS NOT NULL THEN
        RAISE EXCEPTION 'pvgis_dataset_snapshot already exists; nothing was changed.';
    END IF;
END $$;
SET LOCAL lock_timeout = '5s';


CREATE TABLE pvgis_dataset_snapshot (
    cache_key character varying(512) NOT NULL,
    kind character varying(16) NOT NULL,
    payload bytea NOT NULL,
    payload_sha256 character varying(64) NOT NULL,
    stored_at timestamp with time zone NOT NULL,
    CONSTRAINT pk_pvgis_dataset_snapshot PRIMARY KEY (cache_key),
    CONSTRAINT ck_pvgis_dataset_snapshot_kind CHECK (kind IN ('REGIONAL_PV', 'PVCALC', 'HOURLY')),
    CONSTRAINT ck_pvgis_dataset_snapshot_payload_sha256_length CHECK (length(payload_sha256) = 64)
);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261223050015_PvgisDatasetSnapshot', '8.0.34');

COMMIT;

