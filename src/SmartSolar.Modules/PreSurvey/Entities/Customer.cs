using SmartSolar.Modules.Identity.Entities;
using SmartSolar.Modules.PreSurvey.Entities;
using SmartSolar.Modules.PreSurvey.Enums;

public sealed class Customer
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    // 2026-12-14 (B2C): SmartSolar serves individual customers only; the customer type, company name and customer tax code were removed.
    public string? Note { get; set; }

    public UserAccount User { get; set; } = null!;
    public ICollection<PropertySite> PropertySites { get; set; } = [];
}