using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.Payments;

namespace SmartSolar.Infrastructure.Persistence.Configurations.InstallationWorkflow;

public sealed class PaymentAttemptConfiguration : IEntityTypeConfiguration<PaymentAttempt>
{
    public void Configure(EntityTypeBuilder<PaymentAttempt> builder)
    {
        builder.ToTable("payment_attempt", t =>
        {
            t.HasCheckConstraint("ck_payment_attempt_status", $"status IN ({string.Join(", ", PaymentStatuses.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_payment_attempt_amount", "amount > 0 AND currency = 'VND'");
            t.HasCheckConstraint("ck_payment_attempt_order_code", "order_code > 0 AND order_code < 9007199254740991");
            t.HasCheckConstraint("ck_payment_attempt_paid_fields", $"status <> '{PaymentStatuses.Paid}' OR (paid_at IS NOT NULL AND amount_paid = amount)");
            // A cash payment is PAID only with who recorded it and its reference (when = paid_at, amount = amount_paid). Business V4: the assigned technician
            // confirms cash directly without a receipt photo, so the evidence file is optional (still recorded for the legacy Admin full-payment confirmation).
            t.HasCheckConstraint("ck_payment_attempt_cash_confirmation",
                $"provider <> '{PaymentProviders.Cash}' OR status <> '{PaymentStatuses.Paid}' OR (confirmed_by_user_id IS NOT NULL AND provider_reference IS NOT NULL)");
            // Cash confirmation fields belong to CASH attempts only.
            t.HasCheckConstraint("ck_payment_attempt_cash_fields_only_for_cash",
                $"provider = '{PaymentProviders.Cash}' OR (confirmed_by_user_id IS NULL AND evidence_file_id IS NULL AND confirmation_note IS NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        // Null for an after-sales-only checkout (its items say what it pays).
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired(false);
        builder.Property(x => x.CustomerUserId).HasColumnName("customer_user_id").IsRequired();
        builder.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(20).IsRequired();
        builder.Property(x => x.OrderCode).HasColumnName("order_code").IsRequired();
        builder.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(25).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(30).IsRequired();
        builder.Property(x => x.ProviderPaymentLinkId).HasColumnName("provider_payment_link_id").HasMaxLength(100);
        builder.Property(x => x.CheckoutUrl).HasColumnName("checkout_url").HasMaxLength(500);
        builder.Property(x => x.QrCode).HasColumnName("qr_code").HasMaxLength(1000);
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at").IsRequired();
        builder.Property(x => x.ProviderReference).HasColumnName("provider_reference").HasMaxLength(100);
        builder.Property(x => x.AmountPaid).HasColumnName("amount_paid").HasPrecision(18, 2);
        builder.Property(x => x.ProviderTransactionAt).HasColumnName("provider_transaction_at");
        builder.Property(x => x.PaidAt).HasColumnName("paid_at");
        builder.Property(x => x.FailureReason).HasColumnName("failure_reason").HasMaxLength(300);
        builder.Property(x => x.LastReconciledAt).HasColumnName("last_reconciled_at");
        builder.Property(x => x.ConfirmedByUserId).HasColumnName("confirmed_by_user_id");
        builder.Property(x => x.EvidenceFileId).HasColumnName("evidence_file_id");
        builder.Property(x => x.ConfirmationNote).HasColumnName("confirmation_note").HasMaxLength(500);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => x.OrderCode).IsUnique().HasDatabaseName("ux_payment_attempt_order_code");
        builder.HasIndex(x => new { x.Provider, x.ProviderReference }).IsUnique().HasFilter("provider_reference IS NOT NULL").HasDatabaseName("ux_payment_attempt_provider_reference");
        // Never two payable links, never two successful payments for one contract.
        builder.HasIndex(x => x.ContractId).IsUnique()
            .HasFilter($"status IN ('{PaymentStatuses.Pending}', '{PaymentStatuses.Processing}')").HasDatabaseName("ux_payment_attempt_one_payable");
        builder.HasIndex(x => new { x.ContractId, x.Status }).IsUnique()
            .HasFilter($"status = '{PaymentStatuses.Paid}'").HasDatabaseName("ux_payment_attempt_one_paid");
        builder.HasIndex(x => new { x.ContractId, x.CreatedAt }).HasDatabaseName("ix_payment_attempt_contract_created_at");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<global::Customer>().WithMany().HasForeignKey(x => x.CustomerUserId).HasPrincipalKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("FK_payment_attempt_user_account_customer_user_id");   // customer(user_id), name kept
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ConfirmedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_confirmed_by");
        builder.HasOne<SmartSolar.Modules.Files.StoredFile>().WithMany().HasForeignKey(x => x.EvidenceFileId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_evidence_file");
    }
}

public sealed class PaymentWebhookEventConfiguration : IEntityTypeConfiguration<PaymentWebhookEvent>
{
    public void Configure(EntityTypeBuilder<PaymentWebhookEvent> builder)
    {
        builder.ToTable("payment_webhook_event", t => t.HasCheckConstraint("ck_payment_webhook_event_outcome",
            $"outcome IN ('{WebhookOutcomes.Applied}', '{WebhookOutcomes.Duplicate}', '{WebhookOutcomes.Ignored}', '{WebhookOutcomes.Rejected}')"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(20).IsRequired();
        builder.Property(x => x.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(64).IsRequired();
        builder.Property(x => x.OrderCode).HasColumnName("order_code");
        builder.Property(x => x.ProviderReference).HasColumnName("provider_reference").HasMaxLength(100);
        builder.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2);
        builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(10);
        builder.Property(x => x.SignatureValid).HasColumnName("signature_valid").IsRequired();
        builder.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Detail).HasColumnName("detail").HasMaxLength(300);
        builder.Property(x => x.ReceivedAt).HasColumnName("received_at").IsRequired();
        builder.HasIndex(x => new { x.Provider, x.PayloadSha256 }).IsUnique().HasDatabaseName("ux_payment_webhook_event_payload");
        builder.HasIndex(x => x.OrderCode).HasDatabaseName("ix_payment_webhook_event_order_code");
    }
}

public sealed class PaymentEventConfiguration : IEntityTypeConfiguration<PaymentEvent>
{
    public void Configure(EntityTypeBuilder<PaymentEvent> builder)
    {
        builder.ToTable("payment_event");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.PaymentAttemptId).HasColumnName("payment_attempt_id").IsRequired();
        // Null for an after-sales-only checkout (its items say what it pays).
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired(false);
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(40).IsRequired();
        builder.Property(x => x.FromStatus).HasColumnName("from_status").HasMaxLength(30);
        builder.Property(x => x.ToStatus).HasColumnName("to_status").HasMaxLength(30);
        builder.Property(x => x.Source).HasColumnName("source").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Detail).HasColumnName("detail").HasMaxLength(300);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(x => new { x.ContractId, x.CreatedAt }).HasDatabaseName("ix_payment_event_contract_created_at");
        builder.HasOne<PaymentAttempt>().WithMany().HasForeignKey(x => x.PaymentAttemptId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// Technician cash receipts (2026-11-27): the review history of each CASH attempt. At most one SUBMITTED and one ACCEPTED per attempt, a receipt number
/// used by one live receipt only, a reviewed receipt always carries who / when, a rejected one its reason.
/// </summary>
public sealed class CashReceiptSubmissionConfiguration : IEntityTypeConfiguration<CashReceiptSubmission>
{
    public void Configure(EntityTypeBuilder<CashReceiptSubmission> builder)
    {
        builder.ToTable("cash_receipt_submission", t =>
        {
            t.HasCheckConstraint("ck_cash_receipt_submission_status", $"status IN ({string.Join(", ", CashReceiptStatuses.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_cash_receipt_submission_amount", "amount > 0");
            // Exactly one context (2026-11-27 unified): an installment of a contract, or an after-sales quotation of a request.
            t.HasCheckConstraint("ck_cash_receipt_submission_context",
                $"(kind = '{CashReceiptKinds.Installment}' AND contract_id IS NOT NULL AND contract_installment_id IS NOT NULL AND service_quotation_id IS NULL AND service_request_id IS NULL)"
                + $" OR (kind = '{CashReceiptKinds.ServiceQuotation}' AND service_quotation_id IS NOT NULL AND service_request_id IS NOT NULL AND contract_id IS NULL AND contract_installment_id IS NULL)"
                + $" OR (kind = '{CashReceiptKinds.ServicePackage}' AND contract_id IS NOT NULL AND contract_installment_id IS NULL AND service_quotation_id IS NULL AND service_request_id IS NULL)");
            t.HasCheckConstraint("ck_cash_receipt_submission_number", "length(trim(receipt_number)) > 0");
            t.HasCheckConstraint("ck_cash_receipt_submission_review",
                $"(status = '{CashReceiptStatuses.Submitted}') = (reviewed_at IS NULL)"
                + $" AND (status NOT IN ('{CashReceiptStatuses.Accepted}', '{CashReceiptStatuses.Rejected}') OR reviewed_by_user_id IS NOT NULL)"
                + $" AND (status <> '{CashReceiptStatuses.Rejected}' OR length(trim(coalesce(review_reason, ''))) > 0)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.PaymentAttemptId).HasColumnName("payment_attempt_id").IsRequired();
        // Existing rows are installment receipts: the column default keeps them valid when the kind column is added.
        builder.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(30).IsRequired().HasDefaultValue(CashReceiptKinds.Installment);
        builder.Property(x => x.ContractId).HasColumnName("contract_id");
        builder.Property(x => x.ContractInstallmentId).HasColumnName("contract_installment_id");
        builder.Property(x => x.ServiceQuotationId).HasColumnName("service_quotation_id");
        builder.Property(x => x.ServiceRequestId).HasColumnName("service_request_id");
        builder.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.ReceiptNumber).HasColumnName("receipt_number").HasMaxLength(100).IsRequired();
        builder.Property(x => x.CollectedByUserId).HasColumnName("collected_by_user_id").IsRequired();
        builder.Property(x => x.CollectedAt).HasColumnName("collected_at").IsRequired();
        builder.Property(x => x.EvidenceFileId).HasColumnName("evidence_file_id").IsRequired();
        builder.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.SubmittedAt).HasColumnName("submitted_at").IsRequired();
        builder.Property(x => x.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
        builder.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
        builder.Property(x => x.ReviewReason).HasColumnName("review_reason").HasMaxLength(500);
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => x.PaymentAttemptId).IsUnique().HasFilter($"status = '{CashReceiptStatuses.Submitted}'")
            .HasDatabaseName("ux_cash_receipt_submission_one_open");
        builder.HasIndex(x => new { x.PaymentAttemptId, x.Status }).IsUnique().HasFilter($"status = '{CashReceiptStatuses.Accepted}'")
            .HasDatabaseName("ux_cash_receipt_submission_one_accepted");
        builder.HasIndex(x => x.ReceiptNumber).IsUnique()
            .HasFilter($"status IN ('{CashReceiptStatuses.Submitted}', '{CashReceiptStatuses.Accepted}')").HasDatabaseName("ux_cash_receipt_submission_live_number");
        builder.HasIndex(x => new { x.Status, x.SubmittedAt }).HasDatabaseName("ix_cash_receipt_submission_status_submitted_at");
        builder.HasIndex(x => x.ContractInstallmentId).HasDatabaseName("ix_cash_receipt_submission_installment");
        builder.HasIndex(x => x.ServiceQuotationId).HasDatabaseName("ix_cash_receipt_submission_service_quotation");
        builder.HasIndex(x => new { x.ServiceRequestId, x.Status }).HasDatabaseName("ix_cash_receipt_submission_service_request_status");
        builder.HasOne<PaymentAttempt>().WithMany().HasForeignKey(x => x.PaymentAttemptId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_attempt");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_contract");
        builder.HasOne<ContractInstallment>().WithMany().HasForeignKey(x => x.ContractInstallmentId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_installment");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceQuotation>().WithMany().HasForeignKey(x => x.ServiceQuotationId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_service_quotation");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceRequest>().WithMany().HasForeignKey(x => x.ServiceRequestId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_service_request");
        builder.HasOne<SmartSolar.Modules.Scheduling.Entities.TechnicianProfile>().WithMany().HasForeignKey(x => x.CollectedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_collected_by");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.ReviewedByUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_reviewed_by");
        builder.HasOne<SmartSolar.Modules.Files.StoredFile>().WithMany().HasForeignKey(x => x.EvidenceFileId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_cash_receipt_submission_evidence_file");
    }
}

/// <summary>Allocation lines of a checkout: exactly one target per line, amounts are whole VND.</summary>
public sealed class PaymentAttemptItemConfiguration : IEntityTypeConfiguration<PaymentAttemptItem>
{
    public void Configure(EntityTypeBuilder<PaymentAttemptItem> builder)
    {
        builder.ToTable("payment_attempt_item", t =>
        {
            t.HasCheckConstraint("ck_payment_attempt_item_type", $"item_type IN ({string.Join(", ", PaymentItemTypes.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_payment_attempt_item_status", $"status IN ({string.Join(", ", PaymentItemStatuses.All.Select(s => $"'{s}'"))})");
            t.HasCheckConstraint("ck_payment_attempt_item_amount", "amount > 0");
            // Exactly one target per line: the contract, a package, an after-sales quotation, or an installation quotation paid before its contract.
            t.HasCheckConstraint("ck_payment_attempt_item_target",
                "(CASE WHEN contract_id IS NULL THEN 0 ELSE 1 END) + (CASE WHEN subscription_id IS NULL THEN 0 ELSE 1 END) + (CASE WHEN quotation_id IS NULL THEN 0 ELSE 1 END)"
                + " + (CASE WHEN installation_quotation_id IS NULL THEN 0 ELSE 1 END) + (CASE WHEN contract_installment_id IS NULL THEN 0 ELSE 1 END) = 1");
            // An installation-quotation line is always typed as such (and the type always names that target).
            t.HasCheckConstraint("ck_payment_attempt_item_installation_quotation",
                $"(item_type = '{PaymentItemTypes.InstallationQuotation}') = (installation_quotation_id IS NOT NULL)");
            // An installment line (30/70 plan) is always typed as such, and the type always names an installment.
            t.HasCheckConstraint("ck_payment_attempt_item_contract_installment",
                $"(item_type = '{PaymentItemTypes.ContractInstallment}') = (contract_installment_id IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.PaymentAttemptId).HasColumnName("payment_attempt_id").IsRequired();
        builder.Property(x => x.ItemType).HasColumnName("item_type").HasMaxLength(30).IsRequired();
        builder.Property(x => x.ContractId).HasColumnName("contract_id");
        builder.Property(x => x.SubscriptionId).HasColumnName("subscription_id");
        builder.Property(x => x.QuotationId).HasColumnName("quotation_id");
        builder.Property(x => x.InstallationQuotationId).HasColumnName("installation_quotation_id");
        builder.Property(x => x.ContractInstallmentId).HasColumnName("contract_installment_id");
        builder.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Note).HasColumnName("note").HasMaxLength(300);
        builder.HasIndex(x => x.PaymentAttemptId).HasDatabaseName("ix_payment_attempt_item_attempt");
        builder.HasIndex(x => x.SubscriptionId).HasDatabaseName("ix_payment_attempt_item_subscription");
        builder.HasIndex(x => x.QuotationId).HasDatabaseName("ix_payment_attempt_item_quotation");
        // A checkout lists a package or quotation at most once, and a package or quotation is settled by at most one verified payment.
        builder.HasIndex(x => new { x.PaymentAttemptId, x.ContractId }, "ux_payment_attempt_item_attempt_contract").IsUnique()
            .HasFilter("contract_id IS NOT NULL");
        builder.HasIndex(x => new { x.PaymentAttemptId, x.SubscriptionId }, "ux_payment_attempt_item_attempt_subscription").IsUnique()
            .HasFilter("subscription_id IS NOT NULL");
        builder.HasIndex(x => new { x.PaymentAttemptId, x.QuotationId }, "ux_payment_attempt_item_attempt_quotation").IsUnique()
            .HasFilter("quotation_id IS NOT NULL");
        builder.HasIndex(x => x.SubscriptionId, "ux_payment_attempt_item_settled_subscription").IsUnique()
            .HasFilter($"subscription_id IS NOT NULL AND status = '{PaymentItemStatuses.Settled}'");
        builder.HasIndex(x => x.QuotationId, "ux_payment_attempt_item_settled_quotation").IsUnique()
            .HasFilter($"quotation_id IS NOT NULL AND status = '{PaymentItemStatuses.Settled}'");
        builder.HasIndex(x => x.InstallationQuotationId).HasDatabaseName("ix_payment_attempt_item_installation_quotation");
        builder.HasIndex(x => new { x.PaymentAttemptId, x.InstallationQuotationId }, "ux_payment_attempt_item_attempt_installation_quotation").IsUnique()
            .HasFilter("installation_quotation_id IS NOT NULL");
        // An installation quotation is settled (its contract created) by at most one verified payment.
        builder.HasIndex(x => x.InstallationQuotationId, "ux_payment_attempt_item_settled_installation_quotation").IsUnique()
            .HasFilter($"installation_quotation_id IS NOT NULL AND status = '{PaymentItemStatuses.Settled}'");
        builder.HasIndex(x => x.ContractInstallmentId).HasDatabaseName("ix_payment_attempt_item_contract_installment");
        // An installment is settled by at most one verified payment line (no double collection).
        builder.HasIndex(x => x.ContractInstallmentId, "ux_payment_attempt_item_settled_contract_installment").IsUnique()
            .HasFilter($"contract_installment_id IS NOT NULL AND status = '{PaymentItemStatuses.Settled}'");
        builder.HasOne<PaymentAttempt>().WithMany().HasForeignKey(x => x.PaymentAttemptId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_item_attempt");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_item_contract");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceSubscription>().WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_item_subscription");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceQuotation>().WithMany().HasForeignKey(x => x.QuotationId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_item_quotation");
        builder.HasOne<SmartSolar.Modules.Quotations.Quotation>().WithMany().HasForeignKey(x => x.InstallationQuotationId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_item_installation_quotation");
        builder.HasOne<ContractInstallment>().WithMany().HasForeignKey(x => x.ContractInstallmentId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_payment_attempt_item_contract_installment");
    }
}

/// <summary>Money received but not applied (2026-12-12): append-only record, no status and no workflow (SmartSolar does not refund in the application).</summary>
public sealed class UnappliedPaymentConfiguration : IEntityTypeConfiguration<UnappliedPayment>
{
    public void Configure(EntityTypeBuilder<UnappliedPayment> builder)
    {
        builder.ToTable("unapplied_payment", t => t.HasCheckConstraint("ck_unapplied_payment_amount", "amount > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.PaymentAttemptId).HasColumnName("payment_attempt_id").IsRequired();
        builder.Property(x => x.PaymentAttemptItemId).HasColumnName("payment_attempt_item_id");
        builder.Property(x => x.CustomerUserId).HasColumnName("customer_user_id").IsRequired();
        builder.Property(x => x.ContractId).HasColumnName("contract_id");
        builder.Property(x => x.SubscriptionId).HasColumnName("subscription_id");
        builder.Property(x => x.QuotationId).HasColumnName("quotation_id");
        builder.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2);
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.RecordedAt).HasColumnName("recorded_at");
        builder.Property(x => x.LegacyRefundRecordId).HasColumnName("legacy_refund_record_id");
        builder.HasIndex(x => new { x.RecordedAt, x.Id }).HasDatabaseName("ix_unapplied_payment_recorded_at");
        builder.HasIndex(x => x.PaymentAttemptId).HasDatabaseName("ix_unapplied_payment_payment_attempt");
        // At most one carried-over row per historical refund record (makes the migration's copy idempotent).
        builder.HasIndex(x => x.LegacyRefundRecordId).IsUnique().HasFilter("legacy_refund_record_id IS NOT NULL").HasDatabaseName("ux_unapplied_payment_legacy_refund_record");
        builder.HasOne<PaymentAttempt>().WithMany().HasForeignKey(x => x.PaymentAttemptId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_unapplied_payment_payment_attempt");
        builder.HasOne<PaymentAttemptItem>().WithMany().HasForeignKey(x => x.PaymentAttemptItemId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_unapplied_payment_payment_attempt_item");
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CustomerUserId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_unapplied_payment_customer");
    }
}
