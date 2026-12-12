using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartSolar.Modules.Catalog.Entities;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Infrastructure.Persistence.Configurations.Warranty;

// Business V3 structured warranty. Every foreign key is RESTRICT: a fault or policy referenced by history is never deleted.

internal static class WarrantySql
{
    public static string In(IEnumerable<string> values) => string.Join(", ", values.Select(v => $"'{v}'"));
}

public sealed class DiagnosticFaultConfiguration : IEntityTypeConfiguration<DiagnosticFault>
{
    public void Configure(EntityTypeBuilder<DiagnosticFault> builder)
    {
        builder.ToTable("diagnostic_fault", t =>
        {
            // Catch-all codes are refused by the handler; the database keeps the two plain ones out as a last line.
            t.HasCheckConstraint("ck_diagnostic_fault_no_catch_all", "code NOT IN ('OTHER', 'UNKNOWN')");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.Code).HasColumnName("code").HasMaxLength(60).IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(2000);
        builder.Property(x => x.AppliesTo).HasColumnName("applies_to").HasMaxLength(100).IsRequired();
        builder.Property(x => x.DiagnosticConditions).HasColumnName("diagnostic_conditions").HasMaxLength(2000);
        builder.Property(x => x.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.Ignore(x => x.Scopes);
        builder.HasIndex(x => x.Code).IsUnique().HasDatabaseName("ux_diagnostic_fault_code");
    }
}

public sealed class WarrantyPolicyConfiguration : IEntityTypeConfiguration<WarrantyPolicy>
{
    public void Configure(EntityTypeBuilder<WarrantyPolicy> builder)
    {
        builder.ToTable("warranty_policy", t =>
        {
            t.HasCheckConstraint("ck_warranty_policy_category", $"category IN ({WarrantySql.In(WarrantyCategories.All)})");
            t.HasCheckConstraint("ck_warranty_policy_status", $"status IN ({WarrantySql.In(WarrantyPolicyStatuses.All)})");
            t.HasCheckConstraint("ck_warranty_policy_provider", $"provider IN ({WarrantySql.In(WarrantyProviders.All)})");
            t.HasCheckConstraint("ck_warranty_policy_start_rule", $"start_rule IN ({WarrantySql.In(WarrantyStartRules.All)})");
            t.HasCheckConstraint("ck_warranty_policy_duration", "duration_months BETWEEN 1 AND 600 AND version >= 1");
            t.HasCheckConstraint("ck_warranty_policy_product",
                $"(category = '{WarrantyCategories.Manufacturer}') = (product_id IS NOT NULL)");
            // Free replacement: manufacturer policies only; conditions / exclusions only with a replacement period.
            t.HasCheckConstraint("ck_warranty_policy_replacement_model", $"replacement_terms_model IN ({WarrantySql.In(ReplacementTermsModels.All)})");
            t.HasCheckConstraint("ck_warranty_policy_replacement",
                $"(replacement_duration_months IS NULL AND replacement_conditions IS NULL AND replacement_exclusions IS NULL) "
                + $"OR (category = '{WarrantyCategories.Manufacturer}' AND replacement_terms_model = '{ReplacementTermsModels.Independent}' "
                + "AND replacement_duration_months BETWEEN 1 AND 600)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.PolicyKey).HasColumnName("policy_key").HasMaxLength(60).IsRequired();
        builder.Property(x => x.Version).HasColumnName("version").IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasMaxLength(30).IsRequired();
        builder.Property(x => x.ProductId).HasColumnName("product_id");
        builder.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ProviderName).HasColumnName("provider_name").HasMaxLength(200);
        builder.Property(x => x.DurationMonths).HasColumnName("duration_months").IsRequired();
        builder.Property(x => x.StartRule).HasColumnName("start_rule").HasMaxLength(30).IsRequired();
        builder.Property(x => x.Conditions).HasColumnName("conditions").HasMaxLength(2000);
        builder.Property(x => x.Exclusions).HasColumnName("exclusions").HasMaxLength(2000);
        builder.Property(x => x.RequiredEvidence).HasColumnName("required_evidence").HasMaxLength(1000);
        builder.Property(x => x.RemedyScope).HasColumnName("remedy_scope").HasMaxLength(100).IsRequired();
        builder.Property(x => x.SourceReference).HasColumnName("source_reference").HasMaxLength(500);
        // Rows that existed before 2026-12-12 (and rows written by an older API during a rolling deploy) get the legacy model from the column default.
        builder.Property(x => x.ReplacementTermsModel).HasColumnName("replacement_terms_model").HasMaxLength(30).IsRequired()
            .HasDefaultValue(ReplacementTermsModels.LegacyRemedyScope);
        builder.Property(x => x.ReplacementDurationMonths).HasColumnName("replacement_duration_months");
        builder.Property(x => x.ReplacementConditions).HasColumnName("replacement_conditions").HasMaxLength(2000);
        builder.Property(x => x.ReplacementExclusions).HasColumnName("replacement_exclusions").HasMaxLength(2000);
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.ActivatedByUserId).HasColumnName("activated_by_user_id");
        builder.Property(x => x.ActivatedAt).HasColumnName("activated_at");
        builder.Property(x => x.RetiredAt).HasColumnName("retired_at");
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => new { x.PolicyKey, x.Version }).IsUnique().HasDatabaseName("ux_warranty_policy_key_version");
        // At most one ACTIVE version per policy family.
        builder.HasIndex(x => x.PolicyKey).IsUnique().HasFilter($"status = '{WarrantyPolicyStatuses.Active}'").HasDatabaseName("ux_warranty_policy_one_active");
        builder.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_warranty_policy_product");
    }
}

public sealed class WarrantyPolicyFaultConfiguration : IEntityTypeConfiguration<WarrantyPolicyFault>
{
    public void Configure(EntityTypeBuilder<WarrantyPolicyFault> builder)
    {
        builder.ToTable("warranty_policy_fault", t =>
        {
            t.HasCheckConstraint("ck_warranty_policy_fault_treatment", $"treatment IN ({WarrantySql.In(FaultTreatments.All)})");
            t.HasCheckConstraint("ck_warranty_policy_fault_replacement", $"NOT replacement_eligible OR treatment = '{FaultTreatments.Covered}'");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.PolicyId).HasColumnName("policy_id").IsRequired();
        builder.Property(x => x.FaultId).HasColumnName("fault_id").IsRequired();
        builder.Property(x => x.Treatment).HasColumnName("treatment").HasMaxLength(20).IsRequired();
        builder.Property(x => x.ReplacementEligible).HasColumnName("replacement_eligible").HasDefaultValue(false).IsRequired();
        builder.HasIndex(x => new { x.PolicyId, x.FaultId }).IsUnique().HasDatabaseName("ux_warranty_policy_fault");
        builder.HasIndex(x => x.FaultId).HasDatabaseName("ix_warranty_policy_fault_fault");
        builder.HasOne<WarrantyPolicy>().WithMany().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_warranty_policy_fault_policy");
        builder.HasOne<DiagnosticFault>().WithMany().HasForeignKey(x => x.FaultId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_warranty_policy_fault_fault");
    }
}

public sealed class ContractWarrantyItemConfiguration : IEntityTypeConfiguration<ContractWarrantyItem>
{
    public void Configure(EntityTypeBuilder<ContractWarrantyItem> builder)
    {
        builder.ToTable("contract_warranty_item", t =>
        {
            t.HasCheckConstraint("ck_contract_warranty_item_category", $"category IN ({WarrantySql.In(WarrantyCategories.All)})");
            t.HasCheckConstraint("ck_contract_warranty_item_status", $"status IN ({WarrantySql.In(ContractWarrantyItemStatuses.All)})");
            // A snapshotted line carries its whole policy commitment; a missing one carries none (nothing is guessed).
            t.HasCheckConstraint("ck_contract_warranty_item_policy",
                $"(status = '{ContractWarrantyItemStatuses.Snapshotted}') = (policy_id IS NOT NULL AND duration_months IS NOT NULL AND start_rule IS NOT NULL AND remedy_scope IS NOT NULL)");
            t.HasCheckConstraint("ck_contract_warranty_item_replacement_model", $"replacement_terms_model IN ({WarrantySql.In(ReplacementTermsModels.All)})");
            t.HasCheckConstraint("ck_contract_warranty_item_replacement",
                $"(replacement_duration_months IS NULL AND replacement_conditions IS NULL AND replacement_exclusions IS NULL) "
                + $"OR (status = '{ContractWarrantyItemStatuses.Snapshotted}' AND category = '{WarrantyCategories.Manufacturer}' "
                + $"AND replacement_terms_model = '{ReplacementTermsModels.Independent}' AND replacement_duration_months BETWEEN 1 AND 600)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.LineKey).HasColumnName("line_key").HasMaxLength(60).IsRequired();
        builder.Property(x => x.LineNumber).HasColumnName("line_number");
        builder.Property(x => x.ProductId).HasColumnName("product_id");
        builder.Property(x => x.Sku).HasColumnName("sku").HasMaxLength(100);
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(300).IsRequired();
        builder.Property(x => x.Manufacturer).HasColumnName("manufacturer").HasMaxLength(200);
        builder.Property(x => x.Model).HasColumnName("model").HasMaxLength(200);
        builder.Property(x => x.ProductType).HasColumnName("product_type").HasMaxLength(50);
        builder.Property(x => x.Quantity).HasColumnName("quantity").HasPrecision(18, 3).IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasMaxLength(30).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.PolicyId).HasColumnName("policy_id");
        builder.Property(x => x.PolicyKey).HasColumnName("policy_key").HasMaxLength(60);
        builder.Property(x => x.PolicyVersion).HasColumnName("policy_version");
        builder.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(20);
        builder.Property(x => x.ProviderName).HasColumnName("provider_name").HasMaxLength(200);
        builder.Property(x => x.DurationMonths).HasColumnName("duration_months");
        builder.Property(x => x.StartRule).HasColumnName("start_rule").HasMaxLength(30);
        builder.Property(x => x.Conditions).HasColumnName("conditions").HasMaxLength(2000);
        builder.Property(x => x.Exclusions).HasColumnName("exclusions").HasMaxLength(2000);
        builder.Property(x => x.RequiredEvidence).HasColumnName("required_evidence").HasMaxLength(1000);
        builder.Property(x => x.RemedyScope).HasColumnName("remedy_scope").HasMaxLength(100);
        builder.Property(x => x.SourceReference).HasColumnName("source_reference").HasMaxLength(500);
        builder.Property(x => x.ReplacementTermsModel).HasColumnName("replacement_terms_model").HasMaxLength(30).IsRequired()
            .HasDefaultValue(ReplacementTermsModels.LegacyRemedyScope);
        builder.Property(x => x.ReplacementDurationMonths).HasColumnName("replacement_duration_months");
        builder.Property(x => x.ReplacementConditions).HasColumnName("replacement_conditions").HasMaxLength(2000);
        builder.Property(x => x.ReplacementExclusions).HasColumnName("replacement_exclusions").HasMaxLength(2000);
        builder.Property(x => x.FaultsJson).HasColumnName("faults_json").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.HasIndex(x => new { x.ContractId, x.LineKey }).IsUnique().HasDatabaseName("ux_contract_warranty_item_line");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_warranty_item_contract");
        builder.HasOne<WarrantyPolicy>().WithMany().HasForeignKey(x => x.PolicyId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_warranty_item_policy");
    }
}

/// <summary>In-app handwritten contract signatures (Business V3): one per party, immutable, each file used once.</summary>
public sealed class ContractInAppSignatureConfiguration : IEntityTypeConfiguration<ContractInAppSignature>
{
    public void Configure(EntityTypeBuilder<ContractInAppSignature> builder)
    {
        builder.ToTable("contract_in_app_signature", t =>
        {
            t.HasCheckConstraint("ck_contract_in_app_signature_party", $"party IN ({WarrantySql.In(SigningParties.All)})");
            t.HasCheckConstraint("ck_contract_in_app_signature_method", $"method = '{SigningMethods.InAppHandwritten}'");
            t.HasCheckConstraint("ck_contract_in_app_signature_terms", "terms_accepted AND length(document_hash) = 64 AND length(signature_file_sha256) > 0");
            // The company representative always signs under an explicit signatory authorization.
            t.HasCheckConstraint("ck_contract_in_app_signature_company", $"party <> '{SigningParties.Company}' OR signatory_id IS NOT NULL");
            t.HasCheckConstraint("ck_contract_in_app_signature_status", $"status IN ({WarrantySql.In(InAppSignatureStatuses.All)})");
            // A withdrawal always records when, by whom and why (the signature row itself is never deleted).
            t.HasCheckConstraint("ck_contract_in_app_signature_withdrawal",
                $"(status = '{InAppSignatureStatuses.Withdrawn}') = (withdrawn_at IS NOT NULL AND withdrawn_by_user_id IS NOT NULL AND withdrawal_reason IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.Party).HasColumnName("party").HasMaxLength(20).IsRequired();
        builder.Property(x => x.SignerUserId).HasColumnName("signer_user_id").IsRequired();
        builder.Property(x => x.SignerRole).HasColumnName("signer_role").HasMaxLength(30).IsRequired();
        builder.Property(x => x.SignatoryId).HasColumnName("signatory_id");
        builder.Property(x => x.Method).HasColumnName("method").HasMaxLength(30).IsRequired();
        builder.Property(x => x.SignatureFileId).HasColumnName("signature_file_id").IsRequired();
        builder.Property(x => x.SignatureFileSha256).HasColumnName("signature_file_sha256").HasMaxLength(64).IsRequired();
        builder.Property(x => x.DocumentHash).HasColumnName("document_hash").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ApprovedRevision).HasColumnName("approved_revision").IsRequired();
        builder.Property(x => x.TermsAccepted).HasColumnName("terms_accepted").IsRequired();
        builder.Property(x => x.AcceptanceStatementVersion).HasColumnName("acceptance_statement_version").HasMaxLength(60).IsRequired();
        builder.Property(x => x.SignedAt).HasColumnName("signed_at").IsRequired();
        builder.Property(x => x.SigningSession).HasColumnName("signing_session").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.WithdrawnAt).HasColumnName("withdrawn_at");
        builder.Property(x => x.WithdrawnByUserId).HasColumnName("withdrawn_by_user_id");
        builder.Property(x => x.WithdrawalReason).HasColumnName("withdrawal_reason").HasMaxLength(500);
        // One VALID signature per party; withdrawn ones stay as evidence.
        builder.HasIndex(x => new { x.ContractId, x.Party }).IsUnique().HasFilter($"status = '{InAppSignatureStatuses.Valid}'")
            .HasDatabaseName("ux_contract_in_app_signature_party");
        builder.HasIndex(x => x.SignatureFileId).IsUnique().HasDatabaseName("ux_contract_in_app_signature_file");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_in_app_signature_contract");
        builder.HasOne<SmartSolar.Modules.Files.StoredFile>().WithMany().HasForeignKey(x => x.SignatureFileId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_in_app_signature_file");
        builder.HasOne<ContractSignatory>().WithMany().HasForeignKey(x => x.SignatoryId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_in_app_signature_signatory");
    }
}

/// <summary>Company contract signatories authorized by an Admin (history kept; at most one active authorization per user).</summary>
public sealed class ContractSignatoryConfiguration : IEntityTypeConfiguration<ContractSignatory>
{
    public void Configure(EntityTypeBuilder<ContractSignatory> builder)
    {
        builder.ToTable("contract_signatory", t =>
            t.HasCheckConstraint("ck_contract_signatory_revocation", "(revoked_at IS NULL) = (revoked_by_user_id IS NULL) AND (revoked_at IS NULL OR revoke_reason IS NOT NULL)"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(200).IsRequired();
        builder.Property(x => x.MandateReference).HasColumnName("mandate_reference").HasMaxLength(300);
        builder.Property(x => x.AuthorizedByUserId).HasColumnName("authorized_by_user_id").IsRequired();
        builder.Property(x => x.AuthorizedAt).HasColumnName("authorized_at").IsRequired();
        builder.Property(x => x.RevokedAt).HasColumnName("revoked_at");
        builder.Property(x => x.RevokedByUserId).HasColumnName("revoked_by_user_id");
        builder.Property(x => x.RevokeReason).HasColumnName("revoke_reason").HasMaxLength(500);
        builder.HasIndex(x => x.UserId).IsUnique().HasFilter("revoked_at IS NULL").HasDatabaseName("ux_contract_signatory_active_user");
    }
}

/// <summary>The finalized signed contract document (frozen package + generated PDF), one per contract.</summary>
public sealed class ContractFinalDocumentConfiguration : IEntityTypeConfiguration<ContractFinalDocument>
{
    public void Configure(EntityTypeBuilder<ContractFinalDocument> builder)
    {
        builder.ToTable("contract_final_document", t =>
        {
            t.HasCheckConstraint("ck_contract_final_document_status", $"status IN ({WarrantySql.In(ContractFinalDocumentStatuses.All)})");
            // GENERATED only with its stored, hashed file; never reported without one.
            t.HasCheckConstraint("ck_contract_final_document_generated",
                $"(status = '{ContractFinalDocumentStatuses.Generated}') = (file_id IS NOT NULL AND pdf_sha256 IS NOT NULL AND generated_at IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.PackageJson).HasColumnName("package_json").IsRequired();
        builder.Property(x => x.PackageSha256).HasColumnName("package_sha256").HasMaxLength(64).IsRequired();
        builder.Property(x => x.DocumentHash).HasColumnName("document_hash").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ApprovedRevision).HasColumnName("approved_revision").IsRequired();
        builder.Property(x => x.SigningSession).HasColumnName("signing_session").IsRequired();
        builder.Property(x => x.RequestedByUserId).HasColumnName("requested_by_user_id").IsRequired();
        builder.Property(x => x.RequestedAt).HasColumnName("requested_at").IsRequired();
        builder.Property(x => x.Attempts).HasColumnName("attempts").IsRequired();
        builder.Property(x => x.LastAttemptAt).HasColumnName("last_attempt_at");
        builder.Property(x => x.LastError).HasColumnName("last_error").HasMaxLength(500);
        builder.Property(x => x.FileId).HasColumnName("file_id");
        builder.Property(x => x.PdfSha256).HasColumnName("pdf_sha256").HasMaxLength(64);
        builder.Property(x => x.PdfSizeBytes).HasColumnName("pdf_size_bytes");
        builder.Property(x => x.RendererVersion).HasColumnName("renderer_version").HasMaxLength(100);
        builder.Property(x => x.GeneratedAt).HasColumnName("generated_at");
        builder.Property(x => x.LeaseToken).HasColumnName("lease_token");
        builder.Property(x => x.LeaseUntil).HasColumnName("lease_until");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();
        builder.Property(x => x.Revision).HasColumnName("revision").IsConcurrencyToken().IsRequired();
        builder.HasIndex(x => x.ContractId).IsUnique().HasDatabaseName("ux_contract_final_document_contract");
        builder.HasIndex(x => x.Status).HasFilter($"status <> '{ContractFinalDocumentStatuses.Generated}'").HasDatabaseName("ix_contract_final_document_pending");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_final_document_contract");
        builder.HasOne<SmartSolar.Modules.Files.StoredFile>().WithMany().HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_final_document_file");
    }
}

/// <summary>The frozen signing content of one signing session (immutable; history kept across sessions).</summary>
public sealed class ContractSigningSnapshotConfiguration : IEntityTypeConfiguration<ContractSigningSnapshot>
{
    public void Configure(EntityTypeBuilder<ContractSigningSnapshot> builder)
    {
        builder.ToTable("contract_signing_snapshot", t => t.HasCheckConstraint("ck_contract_signing_snapshot_hash", "length(content_sha256) = 64 AND signing_session >= 1"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.ContractId).HasColumnName("contract_id").IsRequired();
        builder.Property(x => x.SigningSession).HasColumnName("signing_session").IsRequired();
        builder.Property(x => x.ApprovedRevision).HasColumnName("approved_revision").IsRequired();
        builder.Property(x => x.ContentJson).HasColumnName("content_json").IsRequired();
        builder.Property(x => x.ContentSha256).HasColumnName("content_sha256").HasMaxLength(64).IsRequired();
        builder.Property(x => x.FrozenByUserId).HasColumnName("frozen_by_user_id").IsRequired();
        builder.Property(x => x.FrozenAt).HasColumnName("frozen_at").IsRequired();
        builder.HasIndex(x => new { x.ContractId, x.SigningSession }).IsUnique().HasDatabaseName("ux_contract_signing_snapshot_session");
        builder.HasOne<CustomerContract>().WithMany().HasForeignKey(x => x.ContractId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_contract_signing_snapshot_contract");
    }
}

/// <summary>Manager confirmations of warranty policy facts per diagnosed item (history kept; one CURRENT per item, type, snapshot and fact).</summary>
public sealed class ServiceItemFactConfirmationConfiguration : IEntityTypeConfiguration<SmartSolar.Modules.AfterSales.ServiceItemFactConfirmation>
{
    public void Configure(EntityTypeBuilder<SmartSolar.Modules.AfterSales.ServiceItemFactConfirmation> builder)
    {
        builder.ToTable("service_item_fact_confirmation", t =>
        {
            t.HasCheckConstraint("ck_service_item_fact_confirmation_fact", $"fact IN ({WarrantySql.In(PolicyFacts.All)})");
            t.HasCheckConstraint("ck_service_item_fact_confirmation_outcome",
                $"(fact = '{PolicyFacts.Conditions}' AND outcome IN ('{PolicyFacts.Satisfied}', '{PolicyFacts.NotSatisfied}')) "
                + $"OR (fact = '{PolicyFacts.Exclusions}' AND outcome IN ('{PolicyFacts.NotApplicable}', '{PolicyFacts.Applies}')) "
                + $"OR (fact = '{PolicyFacts.Evidence}' AND outcome IN ('{PolicyFacts.Sufficient}', '{PolicyFacts.Insufficient}')) "
                + $"OR (fact = '{PolicyFacts.DefectCause}' AND outcome IN ('{PolicyFacts.ProductDefect}', '{PolicyFacts.NotProductDefect}')) "
                + $"OR (fact = '{PolicyFacts.ReplacementConditions}' AND outcome IN ('{PolicyFacts.Satisfied}', '{PolicyFacts.NotSatisfied}')) "
                + $"OR (fact = '{PolicyFacts.ReplacementExclusions}' AND outcome IN ('{PolicyFacts.NotApplicable}', '{PolicyFacts.Applies}'))");
            t.HasCheckConstraint("ck_service_item_fact_confirmation_status",
                $"status IN ({WarrantySql.In(SmartSolar.Modules.AfterSales.FactConfirmationStatuses.All)})");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.RequestId).HasColumnName("request_id").IsRequired();
        builder.Property(x => x.ItemId).HasColumnName("item_id").IsRequired();
        builder.Property(x => x.FaultId).HasColumnName("fault_id").IsRequired();
        builder.Property(x => x.WarrantyType).HasColumnName("warranty_type").HasMaxLength(30).IsRequired();
        builder.Property(x => x.PolicySnapshotId).HasColumnName("policy_snapshot_id").IsRequired();
        builder.Property(x => x.Fact).HasColumnName("fact").HasMaxLength(20).IsRequired();
        builder.Property(x => x.Outcome).HasColumnName("outcome").HasMaxLength(20).IsRequired();
        builder.Property(x => x.EvidenceIds).HasColumnName("evidence_ids").HasMaxLength(800);
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.ConfirmedByUserId).HasColumnName("confirmed_by_user_id").IsRequired();
        builder.Property(x => x.ConfirmedAt).HasColumnName("confirmed_at").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(x => x.SupersededAt).HasColumnName("superseded_at");
        builder.HasIndex(x => new { x.ItemId, x.WarrantyType, x.PolicySnapshotId, x.Fact }).IsUnique()
            .HasFilter($"status = '{SmartSolar.Modules.AfterSales.FactConfirmationStatuses.Current}'").HasDatabaseName("ux_service_item_fact_confirmation_current");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceItem>().WithMany().HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_service_item_fact_confirmation_item");
        builder.HasOne<SmartSolar.Modules.AfterSales.ServiceRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_service_item_fact_confirmation_request");
        builder.HasOne<DiagnosticFault>().WithMany().HasForeignKey(x => x.FaultId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_service_item_fact_confirmation_fault");
        builder.HasOne<ContractWarrantyItem>().WithMany().HasForeignKey(x => x.PolicySnapshotId).OnDelete(DeleteBehavior.Restrict)
            .HasConstraintName("fk_service_item_fact_confirmation_policy_snapshot");
    }
}
