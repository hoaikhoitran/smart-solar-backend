using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartSolar.Modules.CustomerContracts;

/// <summary>
/// Customer identity on a contract (2026-12-13). The full name always comes from the customer's account (the contract's customer snapshot) and is never
/// typed or replaced by the technician. The only identity particular entered by hand is the personal identification number (số định danh cá nhân, printed
/// on the CCCD / căn cước card): exactly 12 digits, stored as a string (leading zeros kept), required before finalization, frozen in the signing content with
/// the rest of the contract. It is never written to logs, notifications or event details.
/// </summary>
public static partial class ContractCustomerIdentity
{
    /// <summary>The supplement key holding the identity number.</summary>
    public const string IdentityNumberKey = "identityNumber";

    public const string IdentityNumberLabel = "Số định danh cá nhân/CCCD";
    public const string FullNameLabel = "Họ và tên khách hàng";

    /// <summary>Earlier supplement keys of the same particular (read for older content; new input is stored under <see cref="IdentityNumberKey"/>).</summary>
    public static readonly IReadOnlyList<string> IdentityNumberAliases = ["identityNumber", "identityDocumentNumber", "idNumber", "citizenId", "citizenIdNumber"];

    /// <summary>Keys that would replace the account's name: refused in a supplement.</summary>
    public static readonly IReadOnlyList<string> NameKeys = ["customerName", "customerFullName", "fullName", "name"];

    [GeneratedRegex("^[0-9]{12}$")]
    private static partial Regex TwelveDigits();

    /// <summary>A 12-digit personal identification number (CCCD / căn cước). Spaces are removed; anything else must be digits.</summary>
    public static string? Normalize(string? value)
    {
        var digits = value?.Replace(" ", "", StringComparison.Ordinal).Trim();
        return digits is not null && TwelveDigits().IsMatch(digits) ? digits : null;
    }

    public static bool IsIdentityKey(string key) => IdentityNumberAliases.Contains(key, StringComparer.OrdinalIgnoreCase);

    public static bool IsNameKey(string key) => NameKeys.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>The identity number held by a supplement (canonical key first, then the older keys), or null.</summary>
    public static string? IdentityNumber(JsonElement? supplement)
    {
        if (supplement is not { ValueKind: JsonValueKind.Object } s) return null;
        foreach (var key in IdentityNumberAliases)
            foreach (var p in s.EnumerateObject())
                if (string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } v)
                    return v.Trim();
        return null;
    }

    public static string? IdentityNumber(string? supplementJson)
    {
        if (string.IsNullOrWhiteSpace(supplementJson)) return null;
        try { return IdentityNumber(JsonDocument.Parse(supplementJson).RootElement.Clone()); }
        catch (JsonException) { return null; }
    }

    /// <summary>The account's full name recorded in the customer snapshot, or null.</summary>
    public static string? FullName(string? customerSnapshot)
    {
        if (string.IsNullOrWhiteSpace(customerSnapshot)) return null;
        try
        {
            return JsonDocument.Parse(customerSnapshot).RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("customerName", out var n)
                   && n.ValueKind == JsonValueKind.String && n.GetString()?.Trim() is { Length: > 0 } name ? name : null;
        }
        catch (JsonException) { return null; }
    }
}
