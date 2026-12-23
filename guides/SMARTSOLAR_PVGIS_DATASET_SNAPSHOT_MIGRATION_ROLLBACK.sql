-- Rollback of 20261223050015_PvgisDatasetSnapshot. Only after the API runs an image WITHOUT this migration (an older image stays ready with the
-- table present, so an application rollback alone does not need this). Drops cached PVGIS datasets only (no business data): every
-- stored fallback is lost and is rebuilt from PVGIS after a re-deploy.
START TRANSACTION;

DROP TABLE pvgis_dataset_snapshot;

DELETE FROM "__EFMigrationsHistory"
WHERE "MigrationId" = '20261223050015_PvgisDatasetSnapshot';

COMMIT;

