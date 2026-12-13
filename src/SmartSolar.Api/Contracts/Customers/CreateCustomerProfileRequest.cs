namespace SmartSolar.Api.Contracts.Customers;

/// <summary>
/// Individual customer profile (B2C only, 2026-12-14). <c>customerType</c>, <c>companyName</c> and <c>taxCode</c> were removed: older clients that still send
/// them are not refused, the values are ignored (unknown JSON members) and never stored.
/// </summary>
public sealed record CreateCustomerProfileRequest(
    string? Note);