using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using SmartSolar.Modules.AfterSales;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Payments;
using SmartSolar.Tests.TestSupport;
using SmartSolar.Tests.Unit.AfterSales;
using SmartSolar.Tests.Unit.InstallationWorkflow;

namespace SmartSolar.Tests.Integration.InstallationWorkflow;

/// <summary>
/// Business V4 (2026-12-12) on a disposable PostgreSQL database: concurrent technician cash confirmations settle the money exactly once, a confirmation
/// racing a cancellation never does both, a countersignature racing a rejection never does both, the relaxed cash constraint, and the deterministic
/// compatibility SQL of migration ContractSignBeforeDepositAndDirectCash (Down → Up with in-flight data; open legacy receipts stay open until the technician confirms).
/// </summary>
[Collection(WallClockSensitiveCollection.Name)]
public sealed class PostgresContractSigningAndCashV4Tests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string V3Migration = "20261211072726_BusinessV3StructuredWarranty";
    private const string V4Migration = "20261211155912_ContractSignBeforeDepositAndDirectCash";

    [PostgresFact]
    public async Task Concurrent_technician_confirmations_of_one_deposit_settle_it_exactly_once()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(async () =>
        {
            await using var db = database.NewContext();
            return await ctx.InstallmentPayments(db).ConfirmCashAsync(flow.TechnicianId, flow.ContractId, 1, attemptId,
                new TechnicianCashConfirmation(amount, i == 0 ? "PT-PG-ONCE" : $"PT-PG-ONCE-{i}", null), None);
        })));
        Assert.Contains(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Contains(r.ErrorCode, new[] { PaymentErrorCodes.AlreadyPaid, PaymentErrorCodes.CashNotSelected }));
        await using var check = database.NewContext();
        var attempt = await check.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        Assert.Equal((PaymentStatuses.Paid, (Guid?)flow.TechnicianId, amount), (attempt.Status, attempt.ConfirmedByUserId, attempt.AmountPaid!.Value));
        Assert.Equal(1, await check.PaymentAttemptItems.CountAsync(i => i.PaymentAttemptId == attemptId && i.Status == PaymentItemStatuses.Settled));
        Assert.Equal(1, await check.PaymentEvents.CountAsync(e => e.PaymentAttemptId == attemptId && e.EventType == "CASH_CONFIRMED"));
        Assert.Equal(1, await check.ContractEvents.CountAsync(e => e.ContractId == flow.ContractId && e.EventType == "DEPOSIT_PAID"));
        var contract = await check.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        Assert.Equal((ContractStatuses.Signed, attempt.PaidAt), (contract.Status, contract.DepositPaidAt));
    }

    [PostgresFact]
    public async Task A_confirmation_racing_the_customers_cancellation_never_both_pays_and_cancels()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, flow, 1);
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        var confirm = Task.Run(async () =>
        {
            await using var db = database.NewContext();
            return (await ctx.InstallmentPayments(db).ConfirmCashAsync(flow.TechnicianId, flow.ContractId, 1, attemptId,
                new TechnicianCashConfirmation(amount, "PT-PG-RACE", null), None)).Succeeded;
        });
        var cancel = Task.Run(async () =>
        {
            await using var db = database.NewContext();
            return (await ctx.InstallmentPayments(db).CancelAsync(InstallmentPayer.Customer, flow.CustomerId, flow.ContractId, 1, None)).Succeeded;
        });
        await Task.WhenAll(confirm, cancel);
        await using var check = database.NewContext();
        var attempt = await check.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attemptId);
        var installment = await check.ContractInstallments.AsNoTracking().SingleAsync(i => i.ContractId == flow.ContractId && i.Sequence == 1);
        if (attempt.Status == PaymentStatuses.Paid)
            Assert.Equal((true, InstallmentStatuses.Paid), (confirm.Result, installment.Status));
        else
            Assert.Equal((false, PaymentStatuses.Cancelled, InstallmentStatuses.Due), (confirm.Result, attempt.Status, installment.Status));
    }

    [PostgresFact]
    public async Task Concurrent_confirmations_of_an_after_sales_quotation_settle_it_once()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = AfterSalesTestContext.CreateOn(database.NewContext());
        var t = await AfterSalesTechnicianCashTests.TechnicianQuotedAsync(ctx);
        var attemptId = await AfterSalesTechnicianCashTests.CashOpenedAsync(ctx, t.H.TechnicianId, t.Quotation.QuotationId);
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            await using var db = database.NewContext();
            return await ctx.Quotations(db).ConfirmCashOnSiteAsync(t.H.TechnicianId, t.Quotation.QuotationId, attemptId,
                new TechnicianCashConfirmation(t.Quotation.CustomerAmount, "PT-PG-AS", null), None);
        })));
        Assert.Contains(results, r => r.Succeeded);
        await using var check = database.NewContext();
        Assert.Equal(QuotationStatuses.Paid, (await check.ServiceQuotations.AsNoTracking().SingleAsync(q => q.Id == t.Quotation.QuotationId)).Status);
        Assert.Equal(1, await check.PaymentAttemptItems.CountAsync(i => i.PaymentAttemptId == attemptId && i.Status == PaymentItemStatuses.Settled));
        Assert.Equal(1, await check.AfterSalesEvents.CountAsync(e => e.SubjectId == t.RequestId && e.EventType == "QUOTATION_PAID"));
    }

    [PostgresFact]
    public async Task A_countersignature_racing_a_rejection_leaves_exactly_one_outcome()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await ContractSigningFlow.PrepareAsync(ctx, flow.ContractId, flow.Manager.Id);
        await ContractSigningFlow.FinalizeAsync(ctx, flow.TechnicianId, flow.ContractId);
        Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, flow.CustomerId, flow.ContractId)).Succeeded);
        var package = (await ctx.ContractSigning().StaffPackageAsync(flow.Manager.Id, flow.ContractId, None)).Value!;
        var image = await ctx.VerifiedFileAsync(flow.Manager.Id, SmartSolar.Modules.Files.FilePurposes.ContractSignature, "png");
        var sign = Task.Run(async () =>
        {
            await using var db = database.NewContext();
            return (await ctx.ContractSigning(db).SignAsCompanyAsync(flow.Manager.Id, flow.ContractId,
                new SignContractInput(package.DocumentHash, package.ApprovedRevision, true, ContractSigningHandlers.StatementVersion, image), None)).Succeeded;
        });
        var reject = Task.Run(async () =>
        {
            await using var db = database.NewContext();
            return (await ctx.ContractSigning(db).RejectAsync(flow.Manager.Id, flow.ContractId, "race", null, None)).Succeeded;
        });
        await Task.WhenAll(sign, reject);
        Assert.NotEqual(sign.Result, reject.Result);
        await using var check = database.NewContext();
        var contract = await check.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == flow.ContractId);
        var valid = await check.ContractInAppSignatures.AsNoTracking().CountAsync(s => s.ContractId == flow.ContractId && s.Status == InAppSignatureStatuses.Valid);
        if (sign.Result) Assert.Equal((ContractStatuses.Signed, ContractTechnicalReviewStatuses.Approved, 2), (contract.Status, contract.TechnicalReviewStatus, valid));
        else Assert.Equal((ContractStatuses.Draft, ContractTechnicalReviewStatuses.Returned, 0), (contract.Status, contract.TechnicalReviewStatus, valid));
    }

    [PostgresFact]
    public async Task A_paid_cash_attempt_needs_its_confirmer_and_reference_but_no_evidence_file()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        await PaymentPlanFlow.PayCashAsync(ctx, flow, 1);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using (var count = new NpgsqlCommand("SELECT count(*) FROM payment_attempt WHERE provider = 'CASH' AND status = 'PAID' AND evidence_file_id IS NULL", connection))
            Assert.Equal(1L, await count.ExecuteScalarAsync());
        await using var strip = new NpgsqlCommand("UPDATE payment_attempt SET confirmed_by_user_id = NULL WHERE provider = 'CASH' AND status = 'PAID'", connection);
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() => strip.ExecuteNonQueryAsync())).SqlState);
    }

    [PostgresFact]
    public async Task The_v4_migration_moves_in_flight_data_deterministically_and_never_marks_anything_paid()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        Guid approvedContract, paidContract, receiptAttempt, legacyReceipt;
        await using (var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            // (1) a V3-approved, unpaid draft; (2) a deposit-first contract whose deposit was paid; (3) a cash attempt with a receipt under review.
            var approved = await PaymentPlanFlow.AgreedAsync(ctx, "Approved V3");
            await ContractSigningFlow.PrepareAsync(ctx, approved.ContractId, approved.Manager.Id);
            await ContractSigningFlow.FinalizeAsync(ctx, approved.TechnicianId, approved.ContractId);
            approvedContract = approved.ContractId;
            var paid = await PaymentPlanFlow.AgreedAsync(ctx, "Deposit-first");
            await PaymentPlanFlow.LegacyDepositFirstAsync(ctx, paid);
            await PaymentPlanFlow.PayCashAsync(ctx, paid, 1);
            paidContract = paid.ContractId;
            var pending = await PaymentPlanFlow.AgreedAsync(ctx, "Receipt under review");
            await PaymentPlanFlow.SignedAsync(ctx, pending);
            receiptAttempt = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, pending, 1);
            legacyReceipt = (await TechnicianCashConfirmationTests.LegacyReceiptAsync(ctx, pending, 1, receiptAttempt, "PT-PG-MIG")).Id;
        }
        // The later migration (simplified installation, 2026-12-12) refuses its Down once its data exists: rewind to the V4 schema first.
        await database.RewindToSchemaAsync(V4Migration);
        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(V3Migration);
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<object?> ScalarAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }
        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        Assert.Equal(0L, await ScalarAsync("SELECT count(*) FROM information_schema.columns WHERE table_name = 'customer_contract' AND column_name = 'deposit_paid_at'"));
        // V3 state of the approved draft (as the V3 Manager approval left it).
        await ExecuteAsync($"UPDATE customer_contract SET technical_review_status = 'APPROVED', technical_reviewed_by_user_id = technical_submitted_by_user_id, "
                           + $"technical_reviewed_at = now() WHERE id = '{approvedContract}'");

        await using (var up = database.NewContext())
        {
            await up.GetService<IMigrator>().MigrateAsync(V4Migration);
            await up.Database.MigrateAsync();   // and the later migrations: today's code continues the in-flight work below
        }
        Assert.Equal("PENDING_REVIEW", await ScalarAsync($"SELECT technical_review_status FROM customer_contract WHERE id = '{approvedContract}'"));
        Assert.Equal(1L, await ScalarAsync($"SELECT count(*) FROM customer_contract WHERE id = '{approvedContract}' AND technical_approved_fingerprint IS NOT NULL"));
        Assert.Equal(1L, await ScalarAsync($"SELECT count(*) FROM customer_contract c JOIN contract_installment i ON i.contract_id = c.id AND i.kind = 'DEPOSIT' "
                                           + $"WHERE c.id = '{paidContract}' AND c.deposit_paid_at = i.paid_at"));
        // A receipt still under review is left open (it protects the customer from paying twice), never accepted or paid by the migration.
        Assert.Equal("SUBMITTED", await ScalarAsync($"SELECT status FROM cash_receipt_submission WHERE id = '{legacyReceipt}'"));
        Assert.Equal("PENDING", await ScalarAsync($"SELECT status FROM payment_attempt WHERE id = '{receiptAttempt}'"));   // never auto-paid
        await using (var head = database.NewContext())
        {
            Assert.Empty(await head.Database.GetPendingMigrationsAsync());
            Assert.Equal(PostgresTestDatabase.LatestMigration, (await head.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Contains(V4Migration, await head.Database.GetAppliedMigrationsAsync());
        }
        // The migrated approved draft is signed by both parties on the V4 rules.
        await using (var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == approvedContract);
            var customer = contract.CustomerUserId;
            Assert.Empty((await ctx.ContractSigning().CustomerPackageAsync(customer, approvedContract, None)).Value!.Blockers);
        }
        // The open legacy receipt keeps blocking the customer's cancellation (no second payment); the technician's confirmation pays once and closes it.
        await using (var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            var installment = await ctx.Db.ContractInstallments.AsNoTracking().SingleAsync(i => i.CurrentPaymentAttemptId == receiptAttempt);
            var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == installment.ContractId);
            Assert.Equal(CashReceiptErrorCodes.UnderReview, (await ctx.InstallmentPayments().CancelAsync(InstallmentPayer.Customer, contract.CustomerUserId, contract.Id, 1, None)).ErrorCode);
            var technician = (await ctx.Db.CashReceiptSubmissions.AsNoTracking().SingleAsync(r => r.Id == legacyReceipt)).CollectedByUserId;
            var confirmed = await ctx.InstallmentPayments().ConfirmCashAsync(technician, contract.Id, 1, receiptAttempt,
                new TechnicianCashConfirmation(installment.Amount, "PT-PG-MIG-OK", null), None);
            Assert.True(confirmed.Succeeded, confirmed.ErrorCode + " " + confirmed.Message);
        }
        Assert.Equal("WITHDRAWN", await ScalarAsync($"SELECT status FROM cash_receipt_submission WHERE id = '{legacyReceipt}'"));
        Assert.Equal(1L, await ScalarAsync($"SELECT count(*) FROM cash_receipt_submission WHERE id = '{legacyReceipt}' AND evidence_file_id IS NOT NULL AND reviewed_at IS NOT NULL"));
        Assert.Equal("PAID", await ScalarAsync($"SELECT status FROM payment_attempt WHERE id = '{receiptAttempt}'"));
    }

    [PostgresFact]
    public async Task The_database_still_refuses_inconsistent_legacy_receipt_rows()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        await using var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext());
        var flow = await PaymentPlanFlow.AgreedAsync(ctx);
        await PaymentPlanFlow.SignedAsync(ctx, flow);
        var attemptId = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, flow, 1);
        var receipt = await TechnicianCashConfirmationTests.LegacyReceiptAsync(ctx, flow, 1, attemptId, "PT-DB-1");
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<string> FailsAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync())).SqlState;
        }
        string Copy(string status, string number, string extra = "NULL, NULL, NULL")
            => "INSERT INTO cash_receipt_submission (id, payment_attempt_id, kind, contract_id, contract_installment_id, amount, receipt_number, collected_by_user_id, collected_at, "
               + "evidence_file_id, note, status, submitted_at, reviewed_by_user_id, reviewed_at, review_reason, revision) "
               + $"SELECT gen_random_uuid(), payment_attempt_id, kind, contract_id, contract_installment_id, amount, '{number}', collected_by_user_id, collected_at, evidence_file_id, NULL, "
               + $"'{status}', submitted_at, {extra}, 1 FROM cash_receipt_submission WHERE id = '{receipt.Id}'";
        Assert.Equal(PostgresErrorCodes.UniqueViolation, await FailsAsync(Copy(CashReceiptStatuses.Submitted, "PT-DB-2")));   // one open receipt per payment
        Assert.Equal(PostgresErrorCodes.CheckViolation, await FailsAsync(Copy(CashReceiptStatuses.Rejected, "PT-DB-3", $"'{flow.Manager.Id}', now(), '  '")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await FailsAsync(Copy("PAID", "PT-DB-5", $"'{flow.Manager.Id}', now(), NULL")));
        // The direct confirmation withdraws it (allowed shape: reviewed time, no reason requirement for WITHDRAWN).
        var amount = (await PaymentPlanFlow.InstallmentAsync(ctx, flow.ContractId, 1)).Amount;
        Assert.True((await TechnicianCashConfirmationTests.ConfirmAsync(ctx, flow, 1, attemptId, amount, "PT-DB-OK")).Succeeded);
        await using var check = database.NewContext();
        Assert.Equal(CashReceiptStatuses.Withdrawn, (await check.CashReceiptSubmissions.AsNoTracking().SingleAsync(r => r.Id == receipt.Id)).Status);
    }

    /// <summary>
    /// Representative pre-V4 data through Down (V3 schema) → Up: a V3 draft submitted but not approved, a V3 deposit-first contract signed by the customer and
    /// waiting for the company signature, a fully paid 30/70 contract, receipts SUBMITTED / ACCEPTED / REJECTED, an active installation-wide package term, an
    /// Admin and a Manager signatory authorization. Every row keeps its meaning; the in-flight contracts continue on the V4 rules.
    /// </summary>
    [PostgresFact]
    public async Task The_v4_migration_keeps_representative_pre_v4_data_consistent_and_in_flight_work_continues()
    {
        await using var database = await PostgresTestDatabase.CreateAsync();
        Guid submittedId, awaitingCompanyId, paidId, adminSignatory, managerSignatory, termId, manager;
        PaymentPlanFlow.Agreed awaitingCompany;
        await using (var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            // (1) V3 "submitted, never approved": PENDING_REVIEW without a finalized fingerprint.
            var submitted = await PaymentPlanFlow.AgreedAsync(ctx, "Submitted V3");
            await ContractSigningFlow.PrepareAsync(ctx, submitted.ContractId, submitted.Manager.Id);
            await ContractSigningFlow.FinalizeAsync(ctx, submitted.TechnicianId, submitted.ContractId);
            var v3Submitted = await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == submitted.ContractId);
            v3Submitted.TechnicalApprovedFingerprint = null;   // V3 submission: no fingerprint before the Manager's approval
            v3Submitted.TechnicalApprovedRevision = null;
            await ctx.Db.SaveChangesAsync();
            ctx.Db.ChangeTracker.Clear();
            submittedId = submitted.ContractId;
            // (2) V3 deposit-first: approved, deposit paid (AWAITING_SIGNATURE), signed in the app by the customer, waiting for the company.
            awaitingCompany = await PaymentPlanFlow.AgreedAsync(ctx, "Awaiting company V3");
            await ContractSigningFlow.PrepareAsync(ctx, awaitingCompany.ContractId, awaitingCompany.Manager.Id);
            await ContractSigningFlow.FinalizeAsync(ctx, awaitingCompany.TechnicianId, awaitingCompany.ContractId);
            await PaymentPlanFlow.LegacyDepositFirstAsync(ctx, awaitingCompany);
            await PaymentPlanFlow.PayCashAsync(ctx, awaitingCompany, 1);
            var row = await ctx.Db.CustomerContracts.SingleAsync(c => c.Id == awaitingCompany.ContractId);
            row.TechnicalReviewStatus = ContractTechnicalReviewStatuses.Approved;
            row.TechnicalReviewedByUserId = awaitingCompany.Manager.Id;
            row.TechnicalReviewedAt = ctx.Clock.GetUtcNow();
            await ctx.Db.SaveChangesAsync();
            ctx.Db.ChangeTracker.Clear();
            Assert.True((await ContractSigningFlow.TryCustomerSignAsync(ctx, awaitingCompany.CustomerId, awaitingCompany.ContractId)).Succeeded);
            awaitingCompanyId = awaitingCompany.ContractId;
            manager = awaitingCompany.Manager.Id;
            managerSignatory = (await ctx.Db.ContractSignatories.AsNoTracking().SingleAsync(x => x.UserId == manager)).Id;
            // (3) A fully paid deposit-first contract (paper signature, installation, acceptance, balance).
            var paid = await PaymentPlanFlow.AgreedAsync(ctx, "Fully paid");
            var projectId = await PaymentPlanFlow.CompletionReportedAsync(ctx, paid, legacyPaper: true);
            await PaymentPlanFlow.AcceptAsync(ctx, paid, projectId);
            await PaymentPlanFlow.PayCashAsync(ctx, paid, 2);
            paidId = paid.ContractId;
            // (4) Receipts of the V3 review: ACCEPTED (paid deposit of 3), REJECTED and SUBMITTED on an open cash choice of another contract.
            var receiptFlow = await PaymentPlanFlow.AgreedAsync(ctx, "Receipts");
            await PaymentPlanFlow.SignedAsync(ctx, receiptFlow);
            var open = await TechnicianCashConfirmationTests.CashChosenAsync(ctx, receiptFlow, 1);
            var rejected = await TechnicianCashConfirmationTests.LegacyReceiptAsync(ctx, receiptFlow, 1, open, "PT-HIST-REJ");
            var paidDeposit = await ctx.Db.ContractInstallments.AsNoTracking().SingleAsync(i => i.ContractId == paidId && i.Sequence == 1);
            var accepted = await TechnicianCashConfirmationTests.LegacyReceiptAsync(ctx, paid, 1, paidDeposit.SettledPaymentAttemptId!.Value, "PT-HIST-ACC");
            foreach (var (id, status) in new[] { (rejected.Id, CashReceiptStatuses.Rejected), (accepted.Id, CashReceiptStatuses.Accepted) })
            {
                var r = await ctx.Db.CashReceiptSubmissions.SingleAsync(x => x.Id == id);
                r.Status = status;
                r.ReviewedAt = r.SubmittedAt;
                r.ReviewedByUserId = manager;
                r.ReviewReason = status == CashReceiptStatuses.Rejected ? "Blurred photo" : null;
                await ctx.Db.SaveChangesAsync();
            }
            ctx.Db.ChangeTracker.Clear();
            await TechnicianCashConfirmationTests.LegacyReceiptAsync(ctx, receiptFlow, 1, open, "PT-HIST-SUB");   // still under review at the upgrade
            // (5) An Admin account authorized as signatory under V3 (V4: Managers only).
            var admin = await ctx.Scheduling.SeedStaffAsync("V3 admin signatory", SmartSolar.Modules.Identity.Constants.RoleCodes.Admin);
            adminSignatory = Guid.NewGuid();
            ctx.Db.ContractSignatories.Add(new ContractSignatory
            {
                Id = adminSignatory, UserId = admin.Id, Title = "Director (V3)", AuthorizedByUserId = admin.Id, AuthorizedAt = ctx.Clock.GetUtcNow(),
            });
            await ctx.Db.SaveChangesAsync();
            ctx.Db.ChangeTracker.Clear();
        }
        await using (var after = AfterSalesTestContext.CreateOn(database.NewContext()))
        {
            // (6) An active installation-wide package term bought before 2026-12-10.
            var h = await after.HandedOverAsync();
            termId = (await after.ActiveTermAsync(h, await after.PackageAsync(h.AdminId, SmartSolar.Modules.AfterSales.ServicePackageKinds.DisasterProtection))).Id;
        }
        // The later migration (simplified installation, 2026-12-12) refuses its Down once its data exists: rewind to the V4 schema first.
        await database.RewindToSchemaAsync(V4Migration);

        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        async Task<string> RowAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "-" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            return string.Join(";", rows);
        }
        const string Snapshot = "SELECT id, status, coalesce(technical_review_status, '-'), coalesce(technical_approved_fingerprint, '-'), revision, signing_session FROM customer_contract ORDER BY id";
        const string Money = "SELECT id, status, coalesce(amount_paid, 0), coalesce(confirmed_by_user_id::text, '-') FROM payment_attempt ORDER BY id";
        const string Receipts = "SELECT id, status, coalesce(review_reason, '-'), evidence_file_id FROM cash_receipt_submission ORDER BY id";
        const string Installments = "SELECT id, status, coalesce(paid_amount, 0) FROM contract_installment ORDER BY id";
        const string Terms = "SELECT id, status, starts_at, ends_at, coverage_starts_at FROM service_subscription ORDER BY id";
        const string Signatures = "SELECT id, status, document_hash FROM contract_in_app_signature ORDER BY id";
        const string Signatories = "SELECT id, user_id, coalesce(revoked_at::text, '-') FROM contract_signatory ORDER BY id";
        // The read-only operator scripts (guides/sql) run on this data: every result set as "columns => rows".
        async Task<Dictionary<string, string>> ScriptAsync(string file)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SmartSolar.sln"))) dir = dir.Parent;
            await using var command = new NpgsqlCommand(await File.ReadAllTextAsync(Path.Combine(dir!.FullName, "guides", "sql", file)), connection);
            await using var reader = await command.ExecuteReaderAsync();
            var results = new Dictionary<string, string>();
            do
            {
                if (reader.FieldCount == 0) continue;
                var columns = string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
                var rows = new List<string>();
                while (await reader.ReadAsync())
                    rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "-" : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
                results[results.ContainsKey(columns) ? $"{columns}#{results.Count}" : columns] = string.Join(";", rows);
            } while (await reader.NextResultAsync());
            return results;
        }

        var before = new[] { Snapshot, Money, Receipts, Installments, Terms, Signatures, Signatories }.Select(q => RowAsync(q).Result).ToArray();
        var approvedBefore = await RowAsync($"SELECT technical_review_status FROM customer_contract WHERE id = '{awaitingCompanyId}'");

        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(V3Migration);
        // Preflight at the V3 schema (what the operator runs on production): it reads, it writes nothing.
        var preflight = await ScriptAsync("business-v4-preflight-readonly.sql");
        Assert.True(preflight.Count >= 15, string.Join("\n", preflight.Keys));
        Assert.Equal(before[0], await RowAsync(Snapshot));
        await using (var up = database.NewContext())
        {
            await up.GetService<IMigrator>().MigrateAsync(V4Migration);
            await up.Database.MigrateAsync();   // and the later migrations: today's code continues the in-flight work below
        }
        var verify = await ScriptAsync("business-v4-postmigration-verify-readonly.sql");
        Assert.Contains(PostgresTestDatabase.LatestMigration, verify.Values);   // check 1: the latest migration (V4 or later) is applied
        Assert.Equal("", verify["id,contract_number,paid_at"]);   // check 2: no paid deposit without deposit_paid_at
        Assert.Contains(verify, r => r.Key.StartsWith("draft_still_approved", StringComparison.Ordinal) && r.Value == "0");   // check 3
        Assert.Contains(verify, r => r.Key.Contains("guard_accepts_in_app_signatures", StringComparison.Ordinal) && r.Value == "True");   // check 4

        // Nothing but the documented compatibility changes: money, installments, receipts, terms, signatures and authorizations are byte-for-byte unchanged.
        var afterRows = new[] { Snapshot, Money, Receipts, Installments, Terms, Signatures, Signatories }.Select(q => RowAsync(q).Result).ToArray();
        for (var i = 1; i < before.Length; i++) Assert.Equal(before[i], afterRows[i]);
        Assert.Equal(before[0], afterRows[0]);   // no DRAFT + APPROVED contract in this dataset: the contract rows are unchanged too
        Assert.Equal(approvedBefore, await RowAsync($"SELECT technical_review_status FROM customer_contract WHERE id = '{awaitingCompanyId}'"));
        Assert.Equal("1", await RowAsync($"SELECT count(*) FROM customer_contract c JOIN contract_installment i ON i.contract_id = c.id AND i.kind = 'DEPOSIT' AND i.status = 'PAID' "
                                          + $"WHERE c.id IN ('{awaitingCompanyId}') AND c.deposit_paid_at = i.paid_at"));
        Assert.Equal("PAID", await RowAsync($"SELECT status FROM customer_contract WHERE id = '{paidId}'"));
        Assert.Equal("1", await RowAsync($"SELECT count(*) FROM customer_contract WHERE id = '{paidId}' AND deposit_paid_at IS NOT NULL"));

        await using (var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            // (1) not finalized: the technician finalizes again before anyone signs.
            var submittedCustomer = (await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == submittedId)).CustomerUserId;
            Assert.Contains("CONTRACT_NOT_FINALIZED", (await ctx.ContractSigning().CustomerPackageAsync(submittedCustomer, submittedId, None)).Value!.Blockers);
            // (5) the V3 Admin signatory can no longer countersign; (2) the Manager signatory completes the customer-signed contract, which is then installable.
            var adminUser = (await ctx.Db.ContractSignatories.AsNoTracking().SingleAsync(x => x.Id == adminSignatory)).UserId;
            Assert.Equal(ContractSigningErrorCodes.SignatoryNotAuthorized, (await ContractSigningFlow.TryManagerCountersignAsync(ctx, adminUser, awaitingCompanyId)).ErrorCode);
            var countersigned = await ContractSigningFlow.TryManagerCountersignAsync(ctx, manager, awaitingCompanyId);
            Assert.True(countersigned.Succeeded, countersigned.ErrorCode + " " + countersigned.Message);
            var contract = await ctx.Db.CustomerContracts.AsNoTracking().SingleAsync(c => c.Id == awaitingCompanyId);
            Assert.Equal((ContractStatuses.Signed, ContractTechnicalReviewStatuses.Approved), (contract.Status, contract.TechnicalReviewStatus));
            Assert.True(ContractStatuses.IsReadyForInstallation(contract));
            Assert.Equal(managerSignatory, (await ctx.Db.ContractInAppSignatures.AsNoTracking().SingleAsync(x => x.ContractId == awaitingCompanyId && x.Party == SigningParties.Company)).SignatoryId);
        }
        // (6) the active term is unchanged and still covered.
        Assert.Equal("ACTIVE", await RowAsync($"SELECT status FROM service_subscription WHERE id = '{termId}'"));
    }
}
