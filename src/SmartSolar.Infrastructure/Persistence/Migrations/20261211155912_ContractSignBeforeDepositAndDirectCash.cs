using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartSolar.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Business V4 (2026-12-12): the customer signs and the Manager countersigns before the 30 % deposit; the assigned technician confirms cash directly.
    /// Adds <c>customer_contract.deposit_paid_at</c> (readiness = SIGNED + deposit paid), relaxes the cash confirmation rule (no evidence file required), accepts
    /// in-app signatures in the 30/70 status guard and moves in-flight contracts to the new rules (see Up). Cash receipts are left unchanged. Backward compatible with the previous API during a rolling deploy (nullable column, looser constraint).
    /// </summary>
    public partial class ContractSignBeforeDepositAndDirectCash : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_attempt_cash_confirmation",
                table: "payment_attempt");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deposit_paid_at",
                table: "customer_contract",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_attempt_cash_confirmation",
                table: "payment_attempt",
                sql: "provider <> 'CASH' OR status <> 'PAID' OR (confirmed_by_user_id IS NOT NULL AND provider_reference IS NOT NULL)");

            // Business V4 compatibility (deterministic, idempotent; PostgreSQL only — the test SQLite databases start empty). Never marks a payment PAID,
            // never deletes a receipt, a signature, a snapshot or an event.
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                // 1. When the deposit was settled, for every contract whose deposit installment is PAID (readiness now needs it explicitly). Re-runnable after
                //    the rolling deploy for deposits settled by an older instance meanwhile (the API also self-heals it when a contract becomes SIGNED).
                migrationBuilder.Sql(@"
UPDATE customer_contract c
SET deposit_paid_at = COALESCE(i.paid_at, i.updated_at)
FROM contract_installment i
WHERE i.contract_id = c.id AND i.kind = 'DEPOSIT' AND i.status = 'PAID' AND c.deposit_paid_at IS NULL;");

                // 2. V3 contracts approved by a Manager but not yet paid or signed (DRAFT + APPROVED): under V4 they are 'finalized, open for signatures'
                //    (PENDING_REVIEW). The approved fingerprint / revision are kept, so the customer can sign the same content; the Manager's countersignature
                //    then completes them. APPROVED now means 'countersigned'. Contracts already past the deposit (AWAITING_SIGNATURE) keep the V3 path.
                migrationBuilder.Sql(@"
UPDATE customer_contract
SET technical_review_status = 'PENDING_REVIEW'
WHERE status = 'DRAFT' AND technical_review_status = 'APPROVED';");

                // 3. Technician cash receipts still SUBMITTED are deliberately left open: an open receipt is what keeps the customer from cancelling or switching
                //    the cash choice while the technician holds the money (no second payment). The assigned technician's direct confirmation closes it
                //    (WITHDRAWN) in the same transaction as the payment; nothing is marked PAID here (runbook: drain the V3 review queue before deploying).

                // 4. The 30/70 status guard (2026-11-18) allowed SIGNED only after finalized paper pages and never from DRAFT: it now also accepts the
                //    in-app signatures (customer + company, current session) and DRAFT -> SIGNED for contracts under the review lifecycle.
                migrationBuilder.Sql(@"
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
            END $$;");


            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_attempt_cash_confirmation",
                table: "payment_attempt");

            migrationBuilder.DropColumn(
                name: "deposit_paid_at",
                table: "customer_contract");

            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
                migrationBuilder.Sql(@"
            CREATE OR REPLACE FUNCTION ss_payment_plan_contract_transition() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.payment_plan IS DISTINCT FROM OLD.payment_plan THEN
                    RAISE EXCEPTION 'the payment plan of contract % cannot change', OLD.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                END IF;
                IF NEW.payment_plan IS NULL OR NEW.status = OLD.status THEN
                    RETURN NULL;
                END IF;
                IF NOT ((OLD.status = 'DRAFT' AND NEW.status IN ('AWAITING_SIGNATURE', 'DISCARDED'))
                        OR (OLD.status = 'AWAITING_SIGNATURE' AND NEW.status = 'SIGNED')
                        OR (OLD.status = 'SIGNED' AND NEW.status = 'PAID')) THEN
                    RAISE EXCEPTION '30/70 contract %: % -> % is not allowed', OLD.id, OLD.status, NEW.status
                        USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                END IF;
                IF NEW.status = 'AWAITING_SIGNATURE' AND NOT EXISTS (SELECT 1 FROM contract_installment i WHERE i.contract_id = NEW.id AND i.kind = 'DEPOSIT' AND i.status = 'PAID') THEN
                    RAISE EXCEPTION '30/70 contract %: the deposit is not paid', NEW.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                END IF;
                IF NEW.status = 'SIGNED' AND NOT EXISTS (SELECT 1 FROM contract_signature_set s WHERE s.contract_id = NEW.id AND s.status = 'FINALIZED') THEN
                    RAISE EXCEPTION '30/70 contract %: no finalized signed pages', NEW.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                END IF;
                IF NEW.status = 'PAID' AND (NOT EXISTS (SELECT 1 FROM contract_installment i WHERE i.contract_id = NEW.id)
                        OR EXISTS (SELECT 1 FROM contract_installment i WHERE i.contract_id = NEW.id AND i.status <> 'PAID')) THEN
                    RAISE EXCEPTION '30/70 contract %: not every installment is paid', NEW.id USING ERRCODE = 'check_violation', CONSTRAINT = 'ck_payment_plan_contract_transition';
                END IF;
                RETURN NULL;
            END $$;");

            // Lossy rollback: cash confirmed directly by a technician (Business V4) has no evidence file, so on PostgreSQL the stricter V3 rule is restored
            // NOT VALID (enforced for new rows, existing V4 rows kept). The data changes of Up (finalized state, deposit time) are not reverted.
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
                migrationBuilder.Sql("ALTER TABLE payment_attempt ADD CONSTRAINT ck_payment_attempt_cash_confirmation CHECK (provider <> 'CASH' OR status <> 'PAID' "
                    + "OR (confirmed_by_user_id IS NOT NULL AND provider_reference IS NOT NULL AND evidence_file_id IS NOT NULL)) NOT VALID;");
            else
                migrationBuilder.AddCheckConstraint(
                    name: "ck_payment_attempt_cash_confirmation",
                    table: "payment_attempt",
                    sql: "provider <> 'CASH' OR status <> 'PAID' OR (confirmed_by_user_id IS NOT NULL AND provider_reference IS NOT NULL AND evidence_file_id IS NOT NULL)");
        }
    }
}
