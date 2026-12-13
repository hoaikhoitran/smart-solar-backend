using Microsoft.EntityFrameworkCore;

namespace SmartSolar.Infrastructure.Persistence;

/// <summary>
/// Foreign-key normalization (2026-12-04; design: guides/database-architecture-audit, Database Architect removal set + technician retarget).
/// Read by the EF model (<see cref="ApplyDatabaseConstraintPolicy"/>), by <see cref="SmartSolarNpgsqlMigrationsSqlGenerator"/>, by migrations
/// <c>RedundantForeignKeyReduction</c> and <c>TechnicianDomainForeignKeyNormalization</c>, and by the PostgreSQL tests.
/// <list type="bullet">
/// <item><see cref="RedundantForeignKeys"/>: single-column FKs that stay in the EF model (relationship, delete behaviour, SQLite schema) but have
/// no PostgreSQL constraint, because an explicit chain of validated, immediate composite FKs (<see cref="Hop"/>) already enforces the same reference.
/// They carry the model annotation <see cref="NoDatabaseConstraint"/>.</item>
/// <item><see cref="RetargetedForeignKeys"/>: technician FKs moved from <c>user_account(id)</c> to <c>technician_profile(user_id)</c> (the profile's
/// primary key), keeping their constraint names.</item>
/// </list>
/// </summary>
public static class ForeignKeyNormalizationCatalog
{
    /// <summary>FK annotation: no PostgreSQL constraint is created for this FK. Value: the covering chain (constraint names, in order).</summary>
    public const string NoDatabaseConstraint = "SmartSolar:NoDatabaseConstraint";

    /// <summary>
    /// One step of a coverage chain: constraint <see cref="Constraint"/> on <see cref="Table"/> maps <see cref="Column"/> to
    /// <see cref="Principal"/>.<see cref="PrincipalColumn"/>. The next hop starts at that principal column; the last hop ends at the target of the
    /// removed FK. Each hop must be a validated, NOT DEFERRABLE foreign key that is not itself removed, whose other columns are NOT NULL or coupled to
    /// <see cref="Column"/> by a listed <see cref="CouplingCheck"/> (MATCH SIMPLE skips a row as soon as one column is NULL).
    /// </summary>
    public sealed record Hop(string Table, string Constraint, string Column, string Principal, string PrincipalColumn);

    /// <summary>A CHECK constraint (exact <c>pg_get_constraintdef</c> text) making <see cref="Columns"/> of <see cref="Table"/> all NULL or all NOT NULL.</summary>
    public sealed record CouplingCheck(string Table, string Name, string Definition, IReadOnlyList<string> Columns);

    /// <summary>
    /// A removed single-column FK and its exact previous definition (Down restores it): FOREIGN KEY (Column) REFERENCES Principal (PrincipalColumn),
    /// ON DELETE <see cref="DeleteRule"/>, ON UPDATE <see cref="UpdateRule"/> (pg codes: 'r' RESTRICT, 'a' NO ACTION), MATCH SIMPLE, not deferrable, no comment.
    /// </summary>
    public sealed record RedundantForeignKey(string Name, string Table, string Column, string Principal, string PrincipalColumn,
        IReadOnlyList<Hop> Coverage, IReadOnlyList<CouplingCheck>? Checks = null, char DeleteRule = 'r', char UpdateRule = 'a')
    {
        public IReadOnlyList<CouplingCheck> CouplingChecks => Checks ?? [];
        public string CoverageDescription => string.Join(" -> ", Coverage.Select(h => h.Constraint));
    }

    private const string CashReceiptContext = """
        CHECK (((((kind)::text = 'INSTALLMENT'::text) AND (contract_id IS NOT NULL) AND (contract_installment_id IS NOT NULL) AND (service_quotation_id IS NULL) AND (service_request_id IS NULL)) OR (((kind)::text = 'SERVICE_QUOTATION'::text) AND (service_quotation_id IS NOT NULL) AND (service_request_id IS NOT NULL) AND (contract_id IS NULL) AND (contract_installment_id IS NULL))))
        """;

    private static readonly CouplingCheck InstallmentContext =
        new("cash_receipt_submission", "ck_cash_receipt_submission_context", CashReceiptContext, ["contract_id", "contract_installment_id"]);

    private static readonly CouplingCheck QuotationContext =
        new("cash_receipt_submission", "ck_cash_receipt_submission_context", CashReceiptContext, ["service_quotation_id", "service_request_id"]);

    /// <summary>The 41 removed FKs (Database Architect's verified set; each chain checked on a migrated database before and after removal).</summary>
    public static readonly IReadOnlyList<RedundantForeignKey> RedundantForeignKeys = ValidatedRedundant(
    [
        new("fk_cash_receipt_submission_contract", "cash_receipt_submission", "contract_id", "customer_contract", "id",
            [new("cash_receipt_submission", "fk_cash_receipt_submission_installment_contract", "contract_id", "contract_installment", "contract_id"),
                new("contract_installment", "fk_contract_installment_contract", "contract_id", "customer_contract", "id")], [InstallmentContext]),
        new("fk_cash_receipt_submission_installment", "cash_receipt_submission", "contract_installment_id", "contract_installment", "id",
            [new("cash_receipt_submission", "fk_cash_receipt_submission_installment_contract", "contract_installment_id", "contract_installment", "id")], [InstallmentContext]),
        new("fk_cash_receipt_submission_service_quotation", "cash_receipt_submission", "service_quotation_id", "service_quotation", "id",
            [new("cash_receipt_submission", "fk_cash_receipt_submission_quotation_request", "service_quotation_id", "service_quotation", "id")], [QuotationContext]),
        new("fk_cash_receipt_submission_service_request", "cash_receipt_submission", "service_request_id", "service_request", "id",
            [new("cash_receipt_submission", "fk_cash_receipt_submission_quotation_request", "service_request_id", "service_quotation", "request_id"),
                new("service_quotation", "fk_service_quotation_request", "request_id", "service_request", "id")], [QuotationContext]),
        new("fk_contract_collection_case_contract", "contract_collection_case", "contract_id", "customer_contract", "id",
            [new("contract_collection_case", "fk_contract_collection_case_contract_owner", "contract_id", "customer_contract", "id")]),
        new("fk_contract_collection_case_customer", "contract_collection_case", "customer_user_id", "user_account", "id",
            [new("contract_collection_case", "fk_contract_collection_case_contract_owner", "customer_user_id", "customer_contract", "customer_user_id"),
                new("customer_contract", "fk_customer_contract_quotation_owner", "customer_user_id", "quotation", "customer_user_id"),
                new("quotation", "FK_quotation_user_account_customer_user_id", "customer_user_id", "user_account", "id")]),
        new("fk_contract_collection_case_installment", "contract_collection_case", "installment_id", "contract_installment", "id",
            [new("contract_collection_case", "fk_contract_collection_case_installment_contract", "installment_id", "contract_installment", "id")]),
        new("fk_contract_signed_page_contract", "contract_signed_page", "contract_id", "customer_contract", "id",
            [new("contract_signed_page", "fk_contract_signed_page_set_contract", "contract_id", "contract_signature_set", "contract_id"),
                new("contract_signature_set", "fk_contract_signature_set_contract", "contract_id", "customer_contract", "id")]),
        new("fk_contract_signed_page_set", "contract_signed_page", "signature_set_id", "contract_signature_set", "id",
            [new("contract_signed_page", "fk_contract_signed_page_set_contract", "signature_set_id", "contract_signature_set", "id")]),
        new("FK_customer_contract_quotation_quotation_id", "customer_contract", "quotation_id", "quotation", "id",
            [new("customer_contract", "fk_customer_contract_quotation_owner", "quotation_id", "quotation", "id")]),
        new("FK_customer_contract_survey_request_survey_request_id", "customer_contract", "survey_request_id", "survey_request", "id",
            [new("customer_contract", "fk_customer_contract_quotation_owner", "survey_request_id", "quotation", "survey_request_id"),
                new("quotation", "fk_quotation_survey_report", "survey_request_id", "onsite_survey_report", "survey_request_id"),
                new("onsite_survey_report", "fk_onsite_survey_report_appointment_survey", "survey_request_id", "technician_appointment", "survey_request_id"),
                new("technician_appointment", "fk_technician_appointment_survey_site", "survey_request_id", "survey_request", "id")]),
        new("FK_customer_contract_user_account_customer_user_id", "customer_contract", "customer_user_id", "user_account", "id",
            [new("customer_contract", "fk_customer_contract_quotation_owner", "customer_user_id", "quotation", "customer_user_id"),
                new("quotation", "FK_quotation_user_account_customer_user_id", "customer_user_id", "user_account", "id")]),
        new("FK_dispatch_request_property_site_property_site_id", "dispatch_request", "property_site_id", "property_site", "id",
            [new("dispatch_request", "fk_dispatch_request_survey_site", "property_site_id", "survey_request", "property_site_id"),
                new("survey_request", "fk_survey_request_property_site", "property_site_id", "property_site", "id")]),
        new("FK_dispatch_request_survey_request_survey_request_id", "dispatch_request", "survey_request_id", "survey_request", "id",
            [new("dispatch_request", "fk_dispatch_request_survey_site", "survey_request_id", "survey_request", "id")]),
        new("FK_installation_equipment_substitution_installation_project_pr~", "installation_equipment_substitution", "project_id", "installation_project", "id",
            [new("installation_equipment_substitution", "fk_installation_equipment_substitution_project_contract", "project_id", "installation_project", "id")]),
        new("fk_installation_equipment_substitution_contract", "installation_equipment_substitution", "contract_id", "customer_contract", "id",
            [new("installation_equipment_substitution", "fk_installation_equipment_substitution_project_contract", "contract_id", "installation_project", "contract_id"),
                new("installation_project", "fk_installation_project_contract_owner", "contract_id", "customer_contract", "id")]),
        new("FK_installation_project_customer_contract_contract_id", "installation_project", "contract_id", "customer_contract", "id",
            [new("installation_project", "fk_installation_project_contract_owner", "contract_id", "customer_contract", "id")]),
        new("FK_installation_project_property_site_property_site_id", "installation_project", "property_site_id", "property_site", "id",
            [new("installation_project", "fk_installation_project_survey_site", "property_site_id", "survey_request", "property_site_id"),
                new("survey_request", "fk_survey_request_property_site", "property_site_id", "property_site", "id")]),
        new("FK_installation_project_survey_request_survey_request_id", "installation_project", "survey_request_id", "survey_request", "id",
            [new("installation_project", "fk_installation_project_survey_site", "survey_request_id", "survey_request", "id")]),
        new("FK_installation_project_user_account_customer_user_id", "installation_project", "customer_user_id", "user_account", "id",
            [new("installation_project", "fk_installation_project_contract_owner", "customer_user_id", "customer_contract", "customer_user_id"),
                new("customer_contract", "fk_customer_contract_quotation_owner", "customer_user_id", "quotation", "customer_user_id"),
                new("quotation", "FK_quotation_user_account_customer_user_id", "customer_user_id", "user_account", "id")]),
        new("fk_installation_schedule_proposal_contract", "installation_schedule_proposal", "contract_id", "customer_contract", "id",
            [new("installation_schedule_proposal", "fk_installation_schedule_proposal_contract_owner", "contract_id", "customer_contract", "id")]),
        new("fk_installation_schedule_proposal_customer", "installation_schedule_proposal", "customer_user_id", "user_account", "id",
            [new("installation_schedule_proposal", "fk_installation_schedule_proposal_contract_owner", "customer_user_id", "customer_contract", "customer_user_id"),
                new("customer_contract", "fk_customer_contract_quotation_owner", "customer_user_id", "quotation", "customer_user_id"),
                new("quotation", "FK_quotation_user_account_customer_user_id", "customer_user_id", "user_account", "id")]),
        new("fk_installation_schedule_proposal_project", "installation_schedule_proposal", "project_id", "installation_project", "id",
            [new("installation_schedule_proposal", "fk_installation_schedule_proposal_project_contract", "project_id", "installation_project", "id")]),
        new("fk_installation_schedule_proposal_property_site", "installation_schedule_proposal", "property_site_id", "property_site", "id",
            [new("installation_schedule_proposal", "fk_installation_schedule_proposal_survey_site", "property_site_id", "survey_request", "property_site_id"),
                new("survey_request", "fk_survey_request_property_site", "property_site_id", "property_site", "id")]),
        new("fk_installation_schedule_proposal_survey_request", "installation_schedule_proposal", "survey_request_id", "survey_request", "id",
            [new("installation_schedule_proposal", "fk_installation_schedule_proposal_survey_site", "survey_request_id", "survey_request", "id")]),
        new("fk_installed_asset_replaces", "installed_asset", "replaces_asset_id", "installed_asset", "id",
            [new("installed_asset", "fk_installed_asset_replaces_project", "replaces_asset_id", "installed_asset", "id")]),
        new("fk_installed_asset_service_request", "installed_asset", "service_request_id", "service_request", "id",
            [new("installed_asset", "fk_installed_asset_service_request_project", "service_request_id", "service_request", "id")]),
        new("FK_onsite_survey_report_survey_request_survey_request_id", "onsite_survey_report", "survey_request_id", "survey_request", "id",
            [new("onsite_survey_report", "fk_onsite_survey_report_appointment_survey", "survey_request_id", "technician_appointment", "survey_request_id"),
                new("technician_appointment", "fk_technician_appointment_survey_site", "survey_request_id", "survey_request", "id")]),
        new("FK_onsite_survey_report_technician_appointment_appointment_id", "onsite_survey_report", "appointment_id", "technician_appointment", "id",
            [new("onsite_survey_report", "fk_onsite_survey_report_appointment_survey", "appointment_id", "technician_appointment", "id")]),
        new("FK_payment_attempt_customer_contract_contract_id", "payment_attempt", "contract_id", "customer_contract", "id",
            [new("payment_attempt", "fk_payment_attempt_contract_owner", "contract_id", "customer_contract", "id")]),
        new("fk_payment_attempt_item_contract", "payment_attempt_item", "contract_id", "customer_contract", "id",
            [new("payment_attempt_item", "fk_payment_attempt_item_attempt_contract", "contract_id", "payment_attempt", "contract_id"),
                new("payment_attempt", "fk_payment_attempt_contract_owner", "contract_id", "customer_contract", "id")]),
        new("FK_quotation_onsite_survey_report_onsite_survey_report_id", "quotation", "onsite_survey_report_id", "onsite_survey_report", "id",
            [new("quotation", "fk_quotation_survey_report", "onsite_survey_report_id", "onsite_survey_report", "id")]),
        new("FK_quotation_survey_request_survey_request_id", "quotation", "survey_request_id", "survey_request", "id",
            [new("quotation", "fk_quotation_survey_report", "survey_request_id", "onsite_survey_report", "survey_request_id"),
                new("onsite_survey_report", "fk_onsite_survey_report_appointment_survey", "survey_request_id", "technician_appointment", "survey_request_id"),
                new("technician_appointment", "fk_technician_appointment_survey_site", "survey_request_id", "survey_request", "id")]),
        new("fk_service_request_customer", "service_request", "customer_user_id", "user_account", "id",
            [new("service_request", "fk_service_request_project_owner", "customer_user_id", "installation_project", "customer_user_id"),
                new("installation_project", "fk_installation_project_contract_owner", "customer_user_id", "customer_contract", "customer_user_id"),
                new("customer_contract", "fk_customer_contract_quotation_owner", "customer_user_id", "quotation", "customer_user_id"),
                new("quotation", "FK_quotation_user_account_customer_user_id", "customer_user_id", "user_account", "id")]),
        new("fk_service_request_project", "service_request", "project_id", "installation_project", "id",
            [new("service_request", "fk_service_request_project_owner", "project_id", "installation_project", "id")]),
        new("fk_service_request_property_site", "service_request", "property_site_id", "property_site", "id",
            [new("service_request", "fk_service_request_project_owner", "property_site_id", "installation_project", "property_site_id"),
                new("installation_project", "fk_installation_project_survey_site", "property_site_id", "survey_request", "property_site_id"),
                new("survey_request", "fk_survey_request_property_site", "property_site_id", "property_site", "id")]),
        new("fk_service_request_suspected_asset", "service_request", "suspected_asset_id", "installed_asset", "id",
            [new("service_request", "fk_service_request_suspected_asset_project", "suspected_asset_id", "installed_asset", "id")]),
        new("fk_service_subscription_contract", "service_subscription", "contract_id", "customer_contract", "id",
            [new("service_subscription", "fk_service_subscription_contract_owner", "contract_id", "customer_contract", "id")]),
        new("fk_service_subscription_customer", "service_subscription", "customer_user_id", "user_account", "id",
            [new("service_subscription", "fk_service_subscription_contract_owner", "customer_user_id", "customer_contract", "customer_user_id"),
                new("customer_contract", "fk_customer_contract_quotation_owner", "customer_user_id", "quotation", "customer_user_id"),
                new("quotation", "FK_quotation_user_account_customer_user_id", "customer_user_id", "user_account", "id")]),
        new("fk_service_subscription_project", "service_subscription", "project_id", "installation_project", "id",
            [new("service_subscription", "fk_service_subscription_project_contract", "project_id", "installation_project", "id")]),
        new("FK_technician_appointment_survey_request_survey_request_id", "technician_appointment", "survey_request_id", "survey_request", "id",
            [new("technician_appointment", "fk_technician_appointment_survey_site", "survey_request_id", "survey_request", "id")]),
    ]);

    /// <summary>A technician FK retargeted to technician_profile(user_id); same name, column, ON DELETE RESTRICT / ON UPDATE NO ACTION, not deferrable.</summary>
    public sealed record RetargetedForeignKey(string Name, string Table, string Column)
    {
        public const string OldPrincipal = "user_account", OldPrincipalColumn = "id", NewPrincipal = "technician_profile", NewPrincipalColumn = "user_id";
        public const char DeleteRule = 'r', UpdateRule = 'a';

        /// <summary>Reserved name of the constraint being built (by Up or Down) before it takes <see cref="Name"/>.</summary>
        public string TempName => $"fkrt_{Table}_{Column}";
    }

    /// <summary>
    /// The 8 retargeted technician FKs. Not included (a TECHNICIAN-role user may legitimately have no technician_profile there):
    /// technician_unavailable_period.technician_user_id (AdminTechnicianHandlers.AddUnavailablePeriodAsync), and
    /// technician_appointment.assigned_technician_user_id / reserved_technician_user_id (existing flows and tests reserve survey appointments for
    /// such users).
    /// </summary>
    public static readonly IReadOnlyList<RetargetedForeignKey> RetargetedForeignKeys = ValidatedRetargets(
    [
        new("FK_cross_zone_authorization_user_account_technician_user_id", "cross_zone_authorization", "technician_user_id"),
        new("FK_dispatch_proposal_user_account_technician_user_id", "dispatch_proposal", "technician_user_id"),
        new("fk_installation_project_responsible_technician", "installation_project", "responsible_technician_user_id"),
        new("fk_installation_schedule_proposal_technician", "installation_schedule_proposal", "technician_user_id"),
        new("fk_installation_slot_offer_technician", "installation_slot_offer", "technician_user_id"),
        new("FK_onsite_survey_report_user_account_technician_user_id", "onsite_survey_report", "technician_user_id"),
        new("fk_service_visit_technician", "service_visit", "technician_user_id"),
        new("fk_technician_schedule_conflict_technician", "technician_schedule_conflict", "technician_user_id"),
    ]);

    /// <summary>
    /// A single-column FK moved from <c>user_account(id)</c> to the <c>user_id</c> of a domain table by an extended normalization migration (same name,
    /// column, ON DELETE RESTRICT / ON UPDATE NO ACTION, not deferrable; nullability, indexes and data unchanged).
    /// </summary>
    public sealed record DomainRetarget(string Name, string Table, string Column)
    {
        /// <summary>Reserved name of the constraint being built (by Up or Down) before it takes <see cref="Name"/>.</summary>
        public string TempName => $"fkrt_{Table}_{Column}";
    }

    /// <summary>One extended retarget migration: its keys, the new principal (table, user_id column) and its ownership markers.</summary>
    public sealed record RetargetPlan(string Tag, string NewPrincipal, IReadOnlyList<DomainRetarget> Keys)
    {
        public const string OldPrincipal = "user_account", OldPrincipalColumn = "id", NewPrincipalColumn = "user_id";
        public const char DeleteRule = 'r', UpdateRule = 'a';
        public string Marker => $"smartsolar:created-by-migration:{Tag}";
        public string RollbackMarker => $"smartsolar:rollback-build:{Tag}";
    }

    /// <summary>
    /// Audit-actor technician FKs whose every writer is a technician tied to a row that already references technician_profile: the current
    /// installation_assignment (material usage, evidence, asset registration, acceptance request), the service_visit technician (service items,
    /// after-sales asset registration, after-sales cash receipts), the project's responsible technician (installment cash receipts) and the
    /// onsite_survey_report technician / eligible assigned technician (survey attachments and amendments). Eligibility itself requires a profile.
    /// </summary>
    public static readonly RetargetPlan TechnicianActorRetargets = ValidatedPlan(new("TechnicianActorForeignKeyNormalization", "technician_profile",
    [
        new("fk_cash_receipt_submission_collected_by", "cash_receipt_submission", "collected_by_user_id"),
        new("fk_installation_material_usage_recorded_by", "installation_material_usage", "recorded_by_user_id"),
        new("fk_installation_material_usage_updated_by", "installation_material_usage", "updated_by_user_id"),
        new("FK_onsite_survey_amendment_user_account_author_user_id", "onsite_survey_amendment", "author_user_id"),
        new("FK_onsite_survey_attachment_user_account_added_by_user_id", "onsite_survey_attachment", "added_by_user_id"),
        new("fk_installation_evidence_added_by", "installation_evidence", "added_by_user_id"),
        new("FK_installed_asset_user_account_registered_by_user_id", "installed_asset", "registered_by_user_id"),
        new("FK_installation_acceptance_user_account_requested_by_user_id", "installation_acceptance", "requested_by_user_id"),
        new("fk_service_item_reported_by", "service_item", "reported_by_user_id"),
    ]));

    /// <summary>
    /// Customer FKs whose every value is the owner of a pre-survey or property site (both require a customer row: CreatePreSurvey and
    /// CreatePropertySite refuse without one; customer rows are never deleted): survey request owner → dispatch request, quotation → contract → payment
    /// attempt, refund, substitution, sales task; the pre-survey owner selects the simulation. Not included: iot_device_binding.customer_user_id (the
    /// owner frozen at binding time, H17; existing flows bind for customers without a customer row).
    /// </summary>
    public static readonly RetargetPlan CustomerRetargets = ValidatedPlan(new("CustomerDomainForeignKeyNormalization", "customer",
    [
        new("FK_dispatch_request_user_account_customer_user_id", "dispatch_request", "customer_user_id"),
        new("fk_installation_equipment_substitution_customer", "installation_equipment_substitution", "customer_user_id"),
        new("FK_payment_attempt_user_account_customer_user_id", "payment_attempt", "customer_user_id"),
        new("FK_quotation_user_account_customer_user_id", "quotation", "customer_user_id"),
        new("fk_refund_record_customer", "refund_record", "customer_user_id"),
        new("fk_sales_task_customer", "sales_task", "customer_user_id"),
        new("fk_selected_simulation_user_account", "selected_simulation", "selected_by_user_id"),
    ]));

    /// <summary>
    /// The unique index on customer(user_id) that the customer FKs reference. EF models it as the alternate key of <c>HasPrincipalKey</c>; the
    /// migration turns the existing index into a unique constraint of the same name (no index is added or removed) and Down turns it back.
    /// </summary>
    public const string CustomerUserKey = "IX_customer_user_id";

    /// <summary>The FK that continues every chain ending at customer(user_id) to user_account.</summary>
    public const string CustomerUserAccountForeignKey = "FK_customer_user_account_user_id";

    /// <summary>Lock wait bound for every DDL statement (a busy table makes the step fail fast; both migrations are re-runnable).</summary>
    public const string LockTimeout = "5s";

    /// <summary>Shorter bound for DDL that takes ACCESS EXCLUSIVE on user_account (every authenticated request reads it).</summary>
    public const string UserAccountLockTimeout = "2s";

    public static string LockTimeoutFor(params string[] tables) => tables.Contains("user_account") ? UserAccountLockTimeout : LockTimeout;

    /// <summary>Ownership evidence on every retargeted constraint (Down only reverts constraints carrying it).</summary>
    public const string RetargetMarker = "smartsolar:created-by-migration:TechnicianDomainForeignKeyNormalization";

    /// <summary>Marks the constraint Down builds under the reserved name; removed when it takes the final name.</summary>
    public const string RetargetRollbackMarker = "smartsolar:rollback-build:TechnicianDomainForeignKeyNormalization";

    /// <summary>Double-quoted SQL identifier (several EF names contain upper case or end with '~').</summary>
    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// Tables dropped by the final schema cleanup (2026-12-13, migration <c>FinalSchemaCleanup</c>). Their entries stay in this catalog unchanged because the
    /// earlier normalization migrations read them (a fresh database still replays those migrations exactly), but they no longer apply to the EF model.
    /// </summary>
    public static readonly IReadOnlySet<string> DroppedTables = new HashSet<string>(StringComparer.Ordinal)
    {
        "cash_receipt_submission", "contract_collection_case", "contract_collection_activity", "installation_slot_offer", "refund_record",
    };

    /// <summary>Marks every catalogued FK in the model; fails fast when one is no longer found under its exact constraint name.</summary>
    public static void ApplyDatabaseConstraintPolicy(this ModelBuilder modelBuilder)
    {
        foreach (var entry in RedundantForeignKeys)
        {
            if (DroppedTables.Contains(entry.Table)) continue;
            var entityType = modelBuilder.Model.GetEntityTypes().SingleOrDefault(e => e.GetTableName() == entry.Table && e.GetSchema() is null && !e.IsOwned())
                ?? throw new InvalidOperationException($"{entry.Name}: table {entry.Table} is not mapped");
            var store = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(entry.Table, null);
            var foreignKey = entityType.GetForeignKeys().SingleOrDefault(fk => fk.Properties.Count == 1
                    && fk.Properties[0].GetColumnName(store) == entry.Column && fk.PrincipalEntityType.GetTableName() == entry.Principal)
                ?? throw new InvalidOperationException($"{entry.Name}: foreign key {entry.Table}.{entry.Column} -> {entry.Principal} not found in the model");
            // The name must be the catalogued (PostgreSQL) name. EF truncates default names to the provider's identifier length and marks the cut
            // with '~' (63 on PostgreSQL); a provider without that limit (SQLite tests) keeps the untruncated name.
            var name = foreignKey.GetConstraintName();
            if (name != entry.Name && !(entry.Name.EndsWith('~') && name is not null && name.StartsWith(entry.Name[..^1], StringComparison.Ordinal)))
                throw new InvalidOperationException($"{entry.Name}: the model names this foreign key {name}");
            foreignKey.SetAnnotation(NoDatabaseConstraint, entry.CoverageDescription);
        }
    }

    private static void CheckIdentifier(string name)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(name) > 63 || name.Contains('\'') || name.Contains('"'))
            throw new InvalidOperationException($"Invalid identifier in the FK normalization catalog: {name}");
    }

    private static IReadOnlyList<RedundantForeignKey> ValidatedRedundant(IReadOnlyList<RedundantForeignKey> keys)
    {
        var removed = keys.Select(k => k.Name).ToHashSet(StringComparer.Ordinal);
        if (removed.Count != keys.Count) throw new InvalidOperationException("Duplicate removed FK");
        foreach (var key in keys)
        {
            CheckIdentifier(key.Name);
            if (key.Coverage.Count == 0 || key.Coverage[0].Table != key.Table || key.Coverage[0].Column != key.Column)
                throw new InvalidOperationException($"{key.Name}: coverage must start at {key.Table}.{key.Column}");
            for (var i = 1; i < key.Coverage.Count; i++)
                if (key.Coverage[i].Table != key.Coverage[i - 1].Principal || key.Coverage[i].Column != key.Coverage[i - 1].PrincipalColumn)
                    throw new InvalidOperationException($"{key.Name}: hop {i + 1} does not continue hop {i}");
            if (key.Coverage[^1].Principal != key.Principal || key.Coverage[^1].PrincipalColumn != key.PrincipalColumn)
                throw new InvalidOperationException($"{key.Name}: coverage does not end at {key.Principal}({key.PrincipalColumn})");
            if (key.Coverage.FirstOrDefault(h => removed.Contains(h.Constraint)) is { } removedHop)
                throw new InvalidOperationException($"{key.Name}: hop {removedHop.Constraint} is itself removed");
            foreach (var hop in key.Coverage) CheckIdentifier(hop.Constraint);
        }
        return keys;
    }

    private static RetargetPlan ValidatedPlan(RetargetPlan plan)
    {
        foreach (var key in plan.Keys) { CheckIdentifier(key.Name); CheckIdentifier(key.TempName); }
        if (plan.Keys.Select(k => k.Name).Distinct().Count() != plan.Keys.Count) throw new InvalidOperationException($"{plan.Tag}: duplicate FK");
        if (plan.Keys.Any(k => RetargetedForeignKeys.Any(r => r.Name == k.Name) || RedundantForeignKeys.Any(r => r.Name == k.Name)))
            throw new InvalidOperationException($"{plan.Tag}: an FK is already handled by another migration");
        return plan;
    }

    private static IReadOnlyList<RetargetedForeignKey> ValidatedRetargets(IReadOnlyList<RetargetedForeignKey> keys)
    {
        foreach (var key in keys) { CheckIdentifier(key.Name); CheckIdentifier(key.TempName); }
        if (keys.Select(k => k.Name).Distinct().Count() != keys.Count) throw new InvalidOperationException("Duplicate retargeted FK");
        return keys;
    }
}
