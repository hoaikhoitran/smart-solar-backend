-- SmartSolar — final schema cleanup, STEP 1 (additive, backward compatible): 20261212192454_OverdueNotificationTracking.
-- Generated with: dotnet ef migrations script 20261212150027_ReplacementPurchaseAndPackageDisclosure 20261212192454_OverdueNotificationTracking --idempotent
-- Adds contract_installment.overdue_notified_at and back-fills it from the earliest collection case of each installment.
-- Safe while the previous API (eaea35b) is running: it ignores the new column. Re-running is a no-op (history check + IS NULL guard).
-- Run with:  psql "$DATABASE_URL" -v ON_ERROR_STOP=1 -f guides/sql/final-schema-cleanup-step1-overdue-notification.idempotent.sql

START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212192454_OverdueNotificationTracking') THEN
    ALTER TABLE contract_installment ADD overdue_notified_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212192454_OverdueNotificationTracking') THEN

    UPDATE contract_installment i
    SET overdue_notified_at = c.first_opened_at
    FROM (SELECT installment_id, min(opened_at) AS first_opened_at FROM contract_collection_case GROUP BY installment_id) c
    WHERE c.installment_id = i.id AND i.overdue_notified_at IS NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212192454_OverdueNotificationTracking') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261212192454_OverdueNotificationTracking', '8.0.34');
    END IF;
END $EF$;
COMMIT;

