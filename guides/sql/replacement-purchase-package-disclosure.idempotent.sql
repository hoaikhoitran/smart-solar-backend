START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    ALTER TABLE survey_request DROP CONSTRAINT ck_survey_request_source;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    ALTER TABLE survey_request ADD origin_pickup_item_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    ALTER TABLE survey_request ADD origin_service_request_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    CREATE TABLE service_package_disclosure_acknowledgement (
        id uuid NOT NULL,
        contract_id uuid NOT NULL,
        customer_user_id uuid NOT NULL,
        acknowledged_by_user_id uuid NOT NULL,
        acknowledged_at timestamp with time zone NOT NULL,
        disclosure_version character varying(40) NOT NULL,
        disclosure_hash character varying(64) NOT NULL,
        disclosure_json text NOT NULL,
        asset_ids character varying(8000) NOT NULL,
        statement character varying(500) NOT NULL,
        channel character varying(30) NOT NULL,
        expires_at timestamp with time zone NOT NULL,
        consumed_at timestamp with time zone,
        payment_attempt_id uuid,
        consumed_by_user_id uuid,
        CONSTRAINT "PK_service_package_disclosure_acknowledgement" PRIMARY KEY (id),
        CONSTRAINT ck_package_disclosure_ack_channel CHECK (channel IN ('CUSTOMER_APP', 'CUSTOMER_PURCHASE')),
        CONSTRAINT ck_package_disclosure_ack_consumed CHECK ((consumed_at IS NULL) = (payment_attempt_id IS NULL) AND (consumed_at IS NULL) = (consumed_by_user_id IS NULL)),
        CONSTRAINT ck_package_disclosure_ack_customer CHECK (acknowledged_by_user_id = customer_user_id),
        CONSTRAINT ck_package_disclosure_ack_expiry CHECK (expires_at > acknowledged_at),
        CONSTRAINT ck_package_disclosure_ack_hash CHECK (length(disclosure_hash) = 64),
        CONSTRAINT fk_package_disclosure_ack_contract FOREIGN KEY (contract_id) REFERENCES customer_contract (id) ON DELETE RESTRICT,
        CONSTRAINT fk_package_disclosure_ack_payment_attempt FOREIGN KEY (payment_attempt_id) REFERENCES payment_attempt (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    CREATE INDEX "IX_survey_request_origin_service_request_id" ON survey_request (origin_service_request_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    CREATE UNIQUE INDEX ux_survey_request_open_replacement_purchase ON survey_request (origin_pickup_item_id) WHERE origin_pickup_item_id IS NOT NULL AND status NOT IN ('Cancelled', 'Closed');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    ALTER TABLE survey_request ADD CONSTRAINT ck_survey_request_replacement_origin CHECK ((source = 'REPLACEMENT_PURCHASE') = (origin_pickup_item_id IS NOT NULL AND origin_service_request_id IS NOT NULL));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    ALTER TABLE survey_request ADD CONSTRAINT ck_survey_request_source CHECK (source IN ('PRE_SURVEY', 'DIRECT_BOOKING', 'REPLACEMENT_PURCHASE'));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    CREATE INDEX ix_package_disclosure_ack_contract ON service_package_disclosure_acknowledgement (contract_id, acknowledged_at);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    CREATE UNIQUE INDEX ux_package_disclosure_ack_attempt ON service_package_disclosure_acknowledgement (payment_attempt_id) WHERE payment_attempt_id IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    ALTER TABLE survey_request ADD CONSTRAINT fk_survey_request_origin_pickup_item FOREIGN KEY (origin_pickup_item_id) REFERENCES equipment_pickup_item (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    ALTER TABLE survey_request ADD CONSTRAINT fk_survey_request_origin_service_request FOREIGN KEY (origin_service_request_id) REFERENCES service_request (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212150027_ReplacementPurchaseAndPackageDisclosure') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261212150027_ReplacementPurchaseAndPackageDisclosure', '8.0.34');
    END IF;
END $EF$;
COMMIT;
