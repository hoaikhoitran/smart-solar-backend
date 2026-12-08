namespace SmartSolar.Infrastructure.Persistence;

/// <summary>
/// The cross-entity integrity constraints added by migration <c>DatabaseIntegrityHardening</c> (2026-12-03; design:
/// <c>guides/database-architecture-audit/10_INTEGRITY_HARDENING_DDL.md</c>). They are raw SQL, not part of the EF model, for two reasons:
/// an EF alternate key would make <c>contract_service_package.subscription_id</c> read-only (it is set at provisioning), and EF cannot
/// declare <c>DEFERRABLE</c> constraints. Each composite FK pins a copied column to the value of its parent (e.g. a project's customer is
/// its contract's customer); nullable composites keep PostgreSQL's MATCH SIMPLE semantics (a NULL optional reference is not checked).
/// The existing single-column FKs are kept. The migration and the PostgreSQL tests both read this inventory.
/// </summary>
public static class IntegrityHardeningCatalog
{
    /// <summary>
    /// A non-partial unique index used as the target of a composite FK. Every key but one contains the primary key, so it cannot fail on data; the
    /// exception is <c>ak_payment_attempt_item_attempt_installment</c>, which also forbids two items for the same installment in one attempt (no write
    /// path creates them; live preflight Q47 checks it before deployment). The index is built CONCURRENTLY under <see cref="BuildName"/> and only then
    /// renamed to <see cref="Name"/> and marked with <see cref="OwnershipMarker"/> in one transaction, so an index named <see cref="Name"/> without
    /// the marker was never created by this migration.
    /// </summary>
    public sealed record ParentKey(string Name, string Table, IReadOnlyList<string> Columns)
    {
        /// <summary>Name reserved for this migration's in-progress build (any relation with it belongs to the migration).</summary>
        public string BuildName => Name + "__hbuild";
    }

    /// <summary>A foreign key added NOT VALID and then validated. <see cref="Deferred"/>: DEFERRABLE INITIALLY DEFERRED (checked at commit).</summary>
    public sealed record ForeignKey(string Id, string Name, string Table, IReadOnlyList<string> Columns, string Principal, IReadOnlyList<string> PrincipalColumns,
        bool Deferred = false);

    public static readonly IReadOnlyList<ParentKey> Keys =
    [
        new("ak_customer_contract_id_customer_survey", "customer_contract", ["id", "customer_user_id", "survey_request_id"]),
        new("ak_customer_contract_id_customer", "customer_contract", ["id", "customer_user_id"]),
        new("ak_survey_request_id_property_site", "survey_request", ["id", "property_site_id"]),
        new("ak_quotation_id_customer_survey", "quotation", ["id", "customer_user_id", "survey_request_id"]),
        new("ak_installation_project_id_customer_property", "installation_project", ["id", "customer_user_id", "property_site_id"]),
        new("ak_installation_project_id_contract", "installation_project", ["id", "contract_id"]),
        new("ak_installed_asset_id_project", "installed_asset", ["id", "project_id"]),
        new("ak_contract_signature_set_id_contract", "contract_signature_set", ["id", "contract_id"]),
        new("ak_contract_installment_id_contract", "contract_installment", ["id", "contract_id"]),
        new("ak_service_quotation_id_request", "service_quotation", ["id", "request_id"]),
        new("ak_service_request_id_project", "service_request", ["id", "project_id"]),
        new("ak_onsite_survey_report_survey_id", "onsite_survey_report", ["survey_request_id", "id"]),
        new("ak_technician_appointment_id_survey", "technician_appointment", ["id", "survey_request_id"]),
        // Non-partial: rows without an installment (NULL) are distinct, so only installment items take part.
        new("ak_payment_attempt_item_attempt_installment", "payment_attempt_item", ["payment_attempt_id", "contract_installment_id"]),
        new("ak_service_subscription_id_package", "service_subscription", ["id", "contract_service_package_id"]),
        new("ak_contract_service_package_id_subscription", "contract_service_package", ["id", "subscription_id"]),
    ];

    public static readonly IReadOnlyList<ForeignKey> ForeignKeys =
    [
        new("H1", "fk_installation_project_contract_owner", "installation_project", ["contract_id", "customer_user_id", "survey_request_id"],
            "customer_contract", ["id", "customer_user_id", "survey_request_id"]),
        new("H2", "fk_installation_project_survey_site", "installation_project", ["survey_request_id", "property_site_id"], "survey_request", ["id", "property_site_id"]),
        new("H3", "fk_customer_contract_quotation_owner", "customer_contract", ["quotation_id", "customer_user_id", "survey_request_id"],
            "quotation", ["id", "customer_user_id", "survey_request_id"]),
        new("H4", "fk_service_request_project_owner", "service_request", ["project_id", "customer_user_id", "property_site_id"],
            "installation_project", ["id", "customer_user_id", "property_site_id"]),
        new("H5", "fk_service_request_suspected_asset_project", "service_request", ["suspected_asset_id", "project_id"], "installed_asset", ["id", "project_id"]),
        new("H6", "fk_contract_signed_page_set_contract", "contract_signed_page", ["signature_set_id", "contract_id"], "contract_signature_set", ["id", "contract_id"]),
        new("H7", "fk_contract_collection_case_installment_contract", "contract_collection_case", ["installment_id", "contract_id"],
            "contract_installment", ["id", "contract_id"]),
        new("H8", "fk_contract_collection_case_contract_owner", "contract_collection_case", ["contract_id", "customer_user_id"],
            "customer_contract", ["id", "customer_user_id"]),
        new("H9", "fk_service_subscription_contract_owner", "service_subscription", ["contract_id", "customer_user_id"], "customer_contract", ["id", "customer_user_id"]),
        new("H10", "fk_service_subscription_project_contract", "service_subscription", ["project_id", "contract_id"], "installation_project", ["id", "contract_id"]),
        new("H11", "fk_cash_receipt_submission_installment_contract", "cash_receipt_submission", ["contract_installment_id", "contract_id"],
            "contract_installment", ["id", "contract_id"]),
        new("H12", "fk_cash_receipt_submission_quotation_request", "cash_receipt_submission", ["service_quotation_id", "service_request_id"],
            "service_quotation", ["id", "request_id"]),
        new("H13", "fk_installation_schedule_proposal_contract_owner", "installation_schedule_proposal", ["contract_id", "customer_user_id", "survey_request_id"],
            "customer_contract", ["id", "customer_user_id", "survey_request_id"]),
        new("H14", "fk_installation_schedule_proposal_survey_site", "installation_schedule_proposal", ["survey_request_id", "property_site_id"],
            "survey_request", ["id", "property_site_id"]),
        new("H15", "fk_installation_schedule_proposal_project_contract", "installation_schedule_proposal", ["project_id", "contract_id"],
            "installation_project", ["id", "contract_id"]),
        new("H16", "fk_installation_equipment_substitution_project_contract", "installation_equipment_substitution", ["project_id", "contract_id"],
            "installation_project", ["id", "contract_id"]),
        new("H18", "fk_installed_asset_service_request_project", "installed_asset", ["service_request_id", "project_id"], "service_request", ["id", "project_id"]),
        new("H19", "fk_payment_attempt_contract_owner", "payment_attempt", ["contract_id", "customer_user_id"], "customer_contract", ["id", "customer_user_id"]),
        // The installment's current attempt must carry an item for THIS installment (an attempt merely existing is not enough).
        new("H20", "fk_contract_installment_current_attempt_item", "contract_installment", ["current_payment_attempt_id", "id"],
            "payment_attempt_item", ["payment_attempt_id", "contract_installment_id"], Deferred: true),
        // The commitment and its provisioned subscription name each other (both written in one SaveChanges at provisioning).
        new("H21a", "fk_contract_service_package_subscription_pair", "contract_service_package", ["subscription_id", "id"],
            "service_subscription", ["id", "contract_service_package_id"], Deferred: true),
        new("H21b", "fk_service_subscription_package_pair", "service_subscription", ["contract_service_package_id", "id"],
            "contract_service_package", ["id", "subscription_id"], Deferred: true),
        new("H22", "fk_dispatch_request_survey_site", "dispatch_request", ["survey_request_id", "property_site_id"], "survey_request", ["id", "property_site_id"]),
        new("H23", "fk_technician_appointment_survey_site", "technician_appointment", ["survey_request_id", "property_site_id"],
            "survey_request", ["id", "property_site_id"]),
        new("H24", "fk_quotation_survey_report", "quotation", ["survey_request_id", "onsite_survey_report_id"], "onsite_survey_report", ["survey_request_id", "id"]),
        new("H25", "fk_onsite_survey_report_appointment_survey", "onsite_survey_report", ["appointment_id", "survey_request_id"],
            "technician_appointment", ["id", "survey_request_id"]),
        new("H26", "fk_installed_asset_replaces_project", "installed_asset", ["replaces_asset_id", "project_id"], "installed_asset", ["id", "project_id"]),
    ];

    /// <summary>Lock wait bound for every DDL statement of the migration (a busy table makes the step fail fast; the migration is safely re-runnable).</summary>
    public const string LockTimeout = "5s";

    /// <summary>
    /// Ownership evidence: the comment the migration sets on every index and constraint it creates, in the same transaction as the creation (constraints)
    /// or the final rename (indexes). Objects that already existed under one of these names are reused without the marker, and Down never drops an
    /// object without it.
    /// </summary>
    public const string OwnershipMarker = "smartsolar:created-by-migration:20261203164330_DatabaseIntegrityHardening";
}
