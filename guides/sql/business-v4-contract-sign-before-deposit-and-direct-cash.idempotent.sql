START TRANSACTION;


DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') THEN
    ALTER TABLE payment_attempt DROP CONSTRAINT ck_payment_attempt_cash_confirmation;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') THEN
    ALTER TABLE customer_contract ADD deposit_paid_at timestamp with time zone;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') THEN
    ALTER TABLE payment_attempt ADD CONSTRAINT ck_payment_attempt_cash_confirmation CHECK (provider <> 'CASH' OR status <> 'PAID' OR (confirmed_by_user_id IS NOT NULL AND provider_reference IS NOT NULL));
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') THEN

    UPDATE customer_contract c
    SET deposit_paid_at = COALESCE(i.paid_at, i.updated_at)
    FROM contract_installment i
    WHERE i.contract_id = c.id AND i.kind = 'DEPOSIT' AND i.status = 'PAID' AND c.deposit_paid_at IS NULL;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') THEN

    UPDATE customer_contract
    SET technical_review_status = 'PENDING_REVIEW'
    WHERE status = 'DRAFT' AND technical_review_status = 'APPROVED';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') THEN

                CREATE OR REPLACE FUNCTION ss_payment_plan_contract_transition() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.payment_plan IS DISTINCT FROM OLD.payment_plan THEN
                        RAISE EXCEPTION 'the payment plan of contract % cannot change', OLD.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                    END IF;
                    IF NEW.payment_plan IS NULL OR NEW.status = OLD.status THEN
                        RETURN NULL;
                    END IF;
                    -- Business V4: a contract under the review lifecycle goes DRAFT -> SIGNED when both parties signed in the app (before the deposit).
                    IF NOT ((OLD.status = 'DRAFT' AND NEW.status IN ('AWAITING_SIGNATURE', 'DISCARDED'))
                            OR (OLD.status = 'DRAFT' AND NEW.status = 'SIGNED' AND NEW.technical_review_status IS NOT NULL)
                            OR (OLD.status = 'AWAITING_SIGNATURE' AND NEW.status = 'SIGNED')
                            OR (OLD.status = 'SIGNED' AND NEW.status = 'PAID')) THEN
                        RAISE EXCEPTION '30/70 contract %: % -> % is not allowed', OLD.id, OLD.status, NEW.status
                            USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                    END IF;
                    IF NEW.status = 'AWAITING_SIGNATURE' AND NOT EXISTS (SELECT 1 FROM contract_installment i WHERE i.contract_id = NEW.id AND i.kind = 'DEPOSIT' AND i.status = 'PAID') THEN
                        RAISE EXCEPTION '30/70 contract %: the deposit is not paid', NEW.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                    END IF;
                    -- SIGNED: finalized paper pages, or a VALID customer and a VALID company in-app signature of the current signing session (Business V3 / V4).
                    IF NEW.status = 'SIGNED'
                       AND NOT EXISTS (SELECT 1 FROM contract_signature_set s WHERE s.contract_id = NEW.id AND s.status = 'FINALIZED')
                       AND NOT (EXISTS (SELECT 1 FROM contract_in_app_signature g WHERE g.contract_id = NEW.id AND g.party = 'CUSTOMER' AND g.status = 'VALID'
                                        AND g.signing_session = NEW.signing_session)
                                AND EXISTS (SELECT 1 FROM contract_in_app_signature g WHERE g.contract_id = NEW.id AND g.party = 'COMPANY' AND g.status = 'VALID'
                                        AND g.signing_session = NEW.signing_session)) THEN
                        RAISE EXCEPTION '30/70 contract %: no finalized signed pages and no complete in-app signature', NEW.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                    END IF;
                    IF NEW.status = 'PAID' AND (NOT EXISTS (SELECT 1 FROM contract_installment i WHERE i.contract_id = NEW.id)
                            OR EXISTS (SELECT 1 FROM contract_installment i WHERE i.contract_id = NEW.id AND i.status <> 'PAID')) THEN
                        RAISE EXCEPTION '30/70 contract %: not every installment is paid', NEW.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                    END IF;
                    RETURN NULL;
                END $$;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261211155912_ContractSignBeforeDepositAndDirectCash') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261211155912_ContractSignBeforeDepositAndDirectCash', '8.0.34');
    END IF;
END $EF$;
COMMIT;

