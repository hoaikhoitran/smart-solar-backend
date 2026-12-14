using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SmartSolar.Modules.Warranty;

namespace SmartSolar.Modules.CustomerContracts;

/// <summary>
/// A payment obligation of the contract (amount owed per installment), without its operational state (status, due date, payments). Since 2026-12-13 new
/// signing content also states when it is payable (<see cref="DueRule"/> + Vietnamese <see cref="DueText"/>), matching the V4 flow: the deposit after both
/// signatures, the balance within the configured hours after the customer's acceptance. Content frozen earlier has neither (its clauses govern).
/// </summary>
public sealed record PaymentObligation(int Sequence, string Kind, decimal Amount, string? DueRule = null, string? DueText = null);

/// <summary>When an installment becomes payable (stated in the signing content).</summary>
public static class PaymentDueRules
{
    public const string AfterBothSignatures = "AFTER_BOTH_SIGNATURES";
    public const string WithinHoursAfterAcceptance = "WITHIN_HOURS_AFTER_ACCEPTANCE";

    /// <remarks>
    /// Since 2026-12-13 the balance text states only "after the customer's acceptance" (owner decision: no hour count in the contract). The rule code and
    /// <paramref name="balanceDueHours"/> still describe the OPERATIONAL deadline the ledger applies (acceptance + configured hours); the text does not repeat it.
    /// </remarks>
    public static PaymentObligation For(ContractInstallment i, int balanceDueHours, bool currentTemplate = false) => currentTemplate
        // 2026-12-14 template (ContractTemplate): the timing stated in its article 4 (no hour count; the deadline stays operational).
        ? i.Kind switch
        {
            InstallmentKinds.Deposit => new(i.Sequence, i.Kind, i.Amount, AfterBothSignatures, ContractTemplate.DepositTiming),
            InstallmentKinds.Balance => new(i.Sequence, i.Kind, i.Amount, WithinHoursAfterAcceptance, ContractTemplate.BalanceTiming),
            _ => new(i.Sequence, i.Kind, i.Amount),
        }
        : i.Kind switch
    {
        InstallmentKinds.Deposit => new(i.Sequence, i.Kind, i.Amount, AfterBothSignatures,
            "Sau khi khách hàng ký và đại diện có thẩm quyền của SmartSolar ký xác nhận hợp đồng"),
        InstallmentKinds.Balance => new(i.Sequence, i.Kind, i.Amount, WithinHoursAfterAcceptance,
            "Sau khi khách hàng nghiệm thu công trình"),
        _ => new(i.Sequence, i.Kind, i.Amount),
    };
}

/// <summary>
/// The complete, immutable contractual content both parties sign (Business V3): contract identity and approval binding, SmartSolar's legal identity, customer and
/// site, references, the approved survey facts, the labelled estimate, the approved configuration, pricing, payment obligations, the warranty schedule (with fault
/// texts as copied), terms and supplement. Operational data (payment status, due dates, signature times) is deliberately absent. Serialized deterministically
/// (declaration order, stored JSON values as stored, UTC instants); its SHA-256 is the signing document hash.
/// </summary>
public sealed record ContractSigningContent(string Format, Guid ContractId, string ContractNumber, int Version, int ApprovedRevision, int SigningSession,
    string CanonicalHash, string WarrantyScheduleFingerprint, CompanyIdentity Company, JsonElement Customer, ContractReferences? References,
    SurveyConclusion? TechnicalSurvey, OnSiteSurveys.PreSurveyEstimate? EstimatedProduction, ApprovedConfiguration? Configuration, string Currency, decimal TotalAmount,
    decimal? InstallationTotal, decimal? ServicePackagesTotal, JsonElement Pricing, IReadOnlyList<PaymentObligation> PaymentObligations, int? InstallationWarrantyMonths,
    IReadOnlyList<ContractWarrantyItemView> WarrantySchedule, string? Terms, JsonElement? Supplement, string AcceptanceStatementVersion, string Disclaimer)
{
    public const string CurrentFormat = "smartsolar-contract-signing-content-v1";
}

/// <summary>
/// The signing content frozen for one signing session when the customer signed (the first signature). The company counter-signs exactly this JSON (same SHA-256)
/// and the finalized PDF is rendered from it. Never updated; a withdrawal starts a new session with a new snapshot; old snapshots stay as history.
/// </summary>
public sealed class ContractSigningSnapshot
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public int SigningSession { get; set; }
    public int ApprovedRevision { get; set; }
    /// <summary>The exact serialized <see cref="ContractSigningContent"/> (the bytes the hash is computed on).</summary>
    public string ContentJson { get; set; } = null!;
    public string ContentSha256 { get; set; } = null!;
    public Guid FrozenByUserId { get; set; }
    public DateTimeOffset FrozenAt { get; set; }
}

public static class SigningContentSerializer
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize(ContractSigningContent content) => JsonSerializer.Serialize(content, Json);

    public static ContractSigningContent Deserialize(string json) => JsonSerializer.Deserialize<ContractSigningContent>(json, Json)!;

    public static string Sha256(string text) => Sha256Bytes(Encoding.UTF8.GetBytes(text));

    public static string Sha256Bytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>
    /// The candidate content of the current session from the approved records (used before the first signature; afterwards only the frozen snapshot counts).
    /// Instants stay UTC and the survey's technician identity is removed, so the same records always give the same bytes.
    /// </summary>
    public static ContractSigningContent Build(CustomerContract c, ContractTechnicalReviewView view, IReadOnlyList<ContractWarrantyItem> schedule,
        IReadOnlyList<ContractInstallment> installments, CompanyIdentity company, string statementVersion, string disclaimer,
        int balanceDueHours = PaymentPlanCalculator.MaxBalanceDueHours)
        => new(ContractSigningContent.CurrentFormat, c.Id, c.ContractNumber, c.Version, c.TechnicalApprovedRevision ?? 0, c.SigningSession, c.CanonicalHash ?? "",
            ContractWarrantySchedule.Fingerprint(schedule),
            new CompanyIdentity { LegalName = company.LegalName.Trim(), Address = company.Address.Trim(), TaxCode = Blank(company.TaxCode), Phone = Blank(company.Phone),
                Email = Blank(company.Email) },
            view.Customer, view.References, view.TechnicalSurvey is { } survey ? survey with { TechnicianUserId = Guid.Empty } : null, view.EstimatedProduction,
            view.ApprovedConfiguration, c.Currency, c.TotalAmount, c.InstallationTotal, c.ServicePackagesTotal, view.Pricing,
            installments.OrderBy(i => i.Sequence).Select(i => PaymentDueRules.For(i, balanceDueHours, ContractTemplate.IsCurrent(c.Terms))).ToList(), c.WarrantyMonths,
            view.WarrantySchedule.Items.OrderBy(i => i.LineNumber ?? int.MaxValue).ThenBy(i => i.LineKey, StringComparer.Ordinal).ToList(), c.Terms, view.Supplement,
            statementVersion, disclaimer);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
