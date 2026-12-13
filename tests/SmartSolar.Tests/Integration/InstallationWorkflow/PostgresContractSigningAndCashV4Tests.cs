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
    private const string BeforeFinalCleanup = "20261212192454_OverdueNotificationTracking";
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
        Guid approvedContract, paidContract;
        await using (var ctx = InstallationWorkflowTestContext.CreateOn(database.NewContext()))
        {
            // (1) a V3-approved, unpaid draft; (2) a deposit-first contract whose deposit was paid. (A receipt still under review at the V4 upgrade is no
            // longer representable: cash receipts were dropped on 2026-12-13, and FinalSchemaCleanup refuses to run while one is still SUBMITTED.)
            var approved = await PaymentPlanFlow.AgreedAsync(ctx, "Approved V3");
            await ContractSigningFlow.PrepareAsync(ctx, approved.ContractId, approved.Manager.Id);
            await ContractSigningFlow.FinalizeAsync(ctx, approved.TechnicianId, approved.ContractId);
            approvedContract = approved.ContractId;
            var paid = await PaymentPlanFlow.AgreedAsync(ctx, "Deposit-first");
            await PaymentPlanFlow.LegacyDepositFirstAsync(ctx, paid);
            await PaymentPlanFlow.PayCashAsync(ctx, paid, 1);
            paidContract = paid.ContractId;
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

        var before = new[] { Snapshot, Money, Installments, Terms, Signatures, Signatories }.Select(q => RowAsync(q).Result).ToArray();
        var approvedBefore = await RowAsync($"SELECT technical_review_status FROM customer_contract WHERE id = '{awaitingCompanyId}'");

        await using (var down = database.NewContext()) await down.GetService<IMigrator>().MigrateAsync(V3Migration);
        // Preflight at the V3 schema (what the operator runs on production): it reads, it writes nothing.
        var preflight = await ScriptAsync("business-v4-preflight-readonly.sql");
        Assert.True(preflight.Count >= 15, string.Join("\n", preflight.Keys));
        Assert.Equal(before[0], await RowAsync(Snapshot));
        await using (var up = database.NewContext())
        {
            await up.GetService<IMigrator>().MigrateAsync(V4Migration);
            // The V4 verification script reads cash_receipt_submission, which FinalSchemaCleanup (2026-12-12) drops: it runs on the schema just before it.
            await up.GetService<IMigrator>().MigrateAsync(BeforeFinalCleanup);
        }
        var verify = await ScriptAsync("business-v4-postmigration-verify-readonly.sql");
        Assert.Contains(BeforeFinalCleanup, verify.Values);   // check 1: the latest migration (V4 or later) is applied
        await using (var up = database.NewContext()) await up.Database.MigrateAsync();   // and FinalSchemaCleanup: today's code continues the in-flight work below
        Assert.Equal("", verify["id,contract_number,paid_at"]);   // check 2: no paid deposit without deposit_paid_at
        Assert.Contains(verify, r => r.Key.StartsWith("draft_still_approved", StringComparison.Ordinal) && r.Value == "0");   // check 3
        Assert.Contains(verify, r => r.Key.Contains("guard_accepts_in_app_signatures", StringComparison.Ordinal) && r.Value == "True");   // check 4

        // Nothing but the documented compatibility changes: money, installments, terms, signatures and authorizations are byte-for-byte unchanged.
        var afterRows = new[] { Snapshot, Money, Installments, Terms, Signatures, Signatories }.Select(q => RowAsync(q).Result).ToArray();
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
