START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD conditions_confirmation_note character varying(1000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD conditions_confirmed_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD conditions_confirmed_by_user_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD conditions_confirmed_version integer;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD fire_safety_suitability character varying(30);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD required_permits character varying(200);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD safety_check_assignment_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD safety_check_note character varying(1000);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD safety_check_status character varying(20);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD safety_checked_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD safety_checked_by_user_id uuid;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE TABLE unapplied_payment (
        id uuid NOT NULL,
        payment_attempt_id uuid NOT NULL,
        payment_attempt_item_id uuid,
        customer_user_id uuid NOT NULL,
        contract_id uuid,
        subscription_id uuid,
        quotation_id uuid,
        amount numeric(18,2) NOT NULL,
        reason character varying(1000) NOT NULL,
        recorded_at timestamp with time zone NOT NULL,
        legacy_refund_record_id uuid,
        CONSTRAINT "PK_unapplied_payment" PRIMARY KEY (id),
        CONSTRAINT ck_unapplied_payment_amount CHECK (amount > 0),
        CONSTRAINT fk_unapplied_payment_customer FOREIGN KEY (customer_user_id) REFERENCES user_account (id) ON DELETE RESTRICT,
        CONSTRAINT fk_unapplied_payment_payment_attempt FOREIGN KEY (payment_attempt_id) REFERENCES payment_attempt (id) ON DELETE RESTRICT,
        CONSTRAINT fk_unapplied_payment_payment_attempt_item FOREIGN KEY (payment_attempt_item_id) REFERENCES payment_attempt_item (id) ON DELETE RESTRICT
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE INDEX "IX_onsite_survey_report_conditions_confirmed_by_user_id" ON onsite_survey_report (conditions_confirmed_by_user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD CONSTRAINT ck_onsite_survey_report_conditions_confirmation CHECK ((conditions_confirmed_version IS NULL) = (conditions_confirmed_at IS NULL) AND (conditions_confirmed_version IS NULL) = (conditions_confirmed_by_user_id IS NULL) AND (conditions_confirmed_version IS NULL OR (conditions_confirmed_version BETWEEN 1 AND version AND conditions_confirmation_note IS NOT NULL)));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD CONSTRAINT ck_onsite_survey_report_fire_safety_suitability CHECK (fire_safety_suitability IS NULL OR fire_safety_suitability IN ('SUITABLE', 'SUITABLE_WITH_CONDITIONS', 'NOT_SUITABLE'));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE INDEX "IX_installation_project_safety_check_assignment_id" ON installation_project (safety_check_assignment_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE INDEX "IX_installation_project_safety_checked_by_user_id" ON installation_project (safety_checked_by_user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD CONSTRAINT ck_installation_project_safety_check CHECK (safety_check_status IS NULL OR (safety_check_status IN ('CONFIRMED', 'ISSUE_REPORTED') AND safety_checked_at IS NOT NULL AND safety_checked_by_user_id IS NOT NULL AND safety_check_assignment_id IS NOT NULL AND (safety_check_status <> 'ISSUE_REPORTED' OR safety_check_note IS NOT NULL)));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE INDEX "IX_unapplied_payment_customer_user_id" ON unapplied_payment (customer_user_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE INDEX ix_unapplied_payment_payment_attempt ON unapplied_payment (payment_attempt_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE INDEX "IX_unapplied_payment_payment_attempt_item_id" ON unapplied_payment (payment_attempt_item_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE INDEX ix_unapplied_payment_recorded_at ON unapplied_payment (recorded_at, id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    CREATE UNIQUE INDEX ux_unapplied_payment_legacy_refund_record ON unapplied_payment (legacy_refund_record_id) WHERE legacy_refund_record_id IS NOT NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD CONSTRAINT fk_installation_project_safety_check_assignment FOREIGN KEY (safety_check_assignment_id) REFERENCES installation_assignment (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ADD CONSTRAINT fk_installation_project_safety_checked_by FOREIGN KEY (safety_checked_by_user_id) REFERENCES user_account (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE onsite_survey_report ADD CONSTRAINT fk_onsite_survey_report_conditions_confirmed_by FOREIGN KEY (conditions_confirmed_by_user_id) REFERENCES user_account (id) ON DELETE RESTRICT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    ALTER TABLE installation_project ALTER COLUMN readiness_status DROP DEFAULT;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN

    INSERT INTO unapplied_payment (id, payment_attempt_id, payment_attempt_item_id, customer_user_id, contract_id, subscription_id, quotation_id, amount, reason,
                                   recorded_at, legacy_refund_record_id)
    SELECT gen_random_uuid(), r.payment_attempt_id, NULL, r.customer_user_id, a.contract_id, r.subscription_id, r.quotation_id, r.original_amount,
           left(r.reason, 1000), r.created_at, r.id
    FROM refund_record r
    JOIN payment_attempt a ON a.id = r.payment_attempt_id
    WHERE r.status = 'PENDING_APPROVAL' AND r.original_amount > 0 AND r.reason LIKE '%received but not applied%'
      AND NOT EXISTS (SELECT 1 FROM unapplied_payment u WHERE u.legacy_refund_record_id = r.id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261212060559_SimplifiedInstallationStartAndNoRefund') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261212060559_SimplifiedInstallationStartAndNoRefund', '8.0.34');
    END IF;
END $EF$;
COMMIT;

