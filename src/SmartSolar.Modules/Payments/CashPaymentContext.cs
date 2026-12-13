namespace SmartSolar.Modules.Payments;

/// <summary>
/// What a CASH payment confirmed directly by the assigned technician must pay (Business V4): one installment of a 30/70 contract, one after-sales
/// quotation of a service request, or a standalone package order of an installation. The payment attempt is the common identity; the caller checks
/// that the technician is assigned to that operation. (The technician cash-receipt submissions and their Sales / Admin review were removed on 2026-12-13.)
/// </summary>
public sealed record CashPaymentContext(string Kind, Guid? ContractId, Guid? ContractInstallmentId, Guid? ServiceQuotationId, Guid? ServiceRequestId)
{
    public static CashPaymentContext ForInstallment(Guid contractId, Guid installmentId) => new(CashPaymentKinds.Installment, contractId, installmentId, null, null);
    public static CashPaymentContext ForServiceQuotation(Guid quotationId, Guid requestId) => new(CashPaymentKinds.ServiceQuotation, null, null, quotationId, requestId);
    public static CashPaymentContext ForServicePackage(Guid contractId) => new(CashPaymentKinds.ServicePackage, contractId, null, null, null);
}

public static class CashPaymentKinds
{
    public const string Installment = "INSTALLMENT";
    public const string ServiceQuotation = "SERVICE_QUOTATION";
    /// <summary>Standalone after-sales package purchase paid in cash: only the package's contract is set; the payment lines name the subscriptions.</summary>
    public const string ServicePackage = "SERVICE_PACKAGE";
}
