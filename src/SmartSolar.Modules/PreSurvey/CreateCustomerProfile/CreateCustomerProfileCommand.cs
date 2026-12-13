namespace SmartSolar.Modules.PreSurvey.CreateCustomerProfile;

/// <summary>An individual customer's profile (B2C only, 2026-12-14: no customer type, company name or customer tax code).</summary>
public sealed record CreateCustomerProfileCommand(
    Guid UserId,
    string? Note);