using SmartSolar.Modules.AdministrativeUnits;
using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.Common.Paging;
using SmartSolar.Modules.Common.Time;
using SmartSolar.Modules.Files;
using SmartSolar.Modules.Identity.PasswordRecovery;
using SmartSolar.Modules.Identity.Security;
using SmartSolar.Modules.IotMonitoring;
using SmartSolar.Modules.Quotations;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.Common;

/// <summary>
/// Supporting rules (Flow 5 and shared helpers of Flows 1–2) whose existing tests miss one scenario category: device credential matching, token hashing,
/// catalog cache keys, display time, paging, password-reset back-off, the business date of the administrative catalog, the live-quotation constraint
/// names, quotation options and safe download names. Normal (N), abnormal (A) and boundary (B) scenarios.
/// </summary>
public sealed class SupportingRulesTests
{
    // ================================================================== IoT device credential (constant-time comparison of the hash)

    [Fact]
    public void IotDeviceCredentials_N_the_presented_secret_matches_its_stored_hash()
        => Assert.True(IotDeviceCredentials.Matches("device-secret-01", IotDeviceCredentials.Hash("device-secret-01")));

    [Theory]
    [InlineData(256, true)]    // B: the longest accepted secret
    [InlineData(257, false)]   // B: one character too long is refused before hashing
    public void IotDeviceCredentials_B_secrets_are_limited_to_256_characters(int length, bool expected)
    {
        var secret = new string('s', length);
        Assert.Equal(expected, IotDeviceCredentials.Matches(secret, IotDeviceCredentials.Hash(secret)));
    }

    [Theory]
    [InlineData("wrong-secret")]   // A
    [InlineData("")]               // A: empty
    [InlineData(null)]             // A: none presented
    public void IotDeviceCredentials_A_a_wrong_or_missing_secret_never_matches(string? presented)
        => Assert.False(IotDeviceCredentials.Matches(presented, IotDeviceCredentials.Hash("device-secret-01")));

    // ================================================================== SecureTokenFactory.Hash

    [Theory]
    [InlineData("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]   // N: SHA-256, lower-case hex
    [InlineData("a", "ca978112ca1bbdcafac231b39a23dc4da786eff8147c4e72b9807785afee48bb")]     // B: a one-character token
    public void SecureTokenFactory_hashes_tokens_with_SHA256(string token, string expected)
        => Assert.Equal(expected, SecureTokenFactory.Hash(token));

    // ================================================================== CatalogCacheKeys.Product

    [Fact]
    public void CatalogCacheKeys_B_the_empty_product_id_still_has_a_versioned_key()
        => Assert.Equal("catalog:product:v2:00000000-0000-0000-0000-000000000000", CatalogCacheKeys.Product(Guid.Empty));

    // ================================================================== DisplayTime.Format

    [Fact]
    public void DisplayTime_B_midnight_crosses_the_local_date_and_negative_offsets_are_signed()
    {
        var vietnam = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
        Assert.Equal("00:00 01/01/2027 (GMT+07:00)", DisplayTime.Format(new DateTimeOffset(2026, 12, 31, 17, 0, 0, TimeSpan.Zero), vietnam));
        var newfoundland = TimeZoneInfo.CreateCustomTimeZone("test-nst", TimeSpan.FromMinutes(-210), "NST", "NST");
        Assert.Equal("20:30 31/12/2026 (GMT-03:30)", DisplayTime.Format(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), newfoundland));
    }

    // ================================================================== PageRequest.Parse

    [Fact]
    public void PageRequest_N_a_valid_page_and_size_are_kept_and_omitting_both_means_unpaged()
    {
        var parsed = PageRequest.Parse(2, 50);
        Assert.True(parsed.Succeeded);
        Assert.Equal(new PageRequest(2, 50), parsed.Value);
        Assert.Null(PageRequest.Parse(null, null).Value);
        Assert.Equal(new PageRequest(3, PageRequest.DefaultPageSize), PageRequest.Parse(3, null).Value);
    }

    // ================================================================== PasswordResetDispatcher.Backoff

    [Theory]
    [InlineData(1, 15)]    // N: first retry
    [InlineData(2, 30)]    // N: doubles
    [InlineData(3, 60)]    // N
    public void PasswordResetDispatcher_backs_off_exponentially(int attempts, int seconds)
        => Assert.Equal(TimeSpan.FromSeconds(seconds), PasswordResetDispatcher.Backoff(attempts));

    // ================================================================== AdministrativeCatalogClock.Today (Vietnam business date)

    [Theory]
    [InlineData("2026-12-14T16:59:59Z", "2026-12-14")]   // B: last second of the local day
    [InlineData("2026-12-14T17:00:00Z", "2026-12-15")]   // B: local midnight is 17:00 UTC
    [InlineData("2026-12-14T03:00:00Z", "2026-12-14")]   // N
    public void AdministrativeCatalogClock_uses_the_Vietnam_date(string utc, string expected)
        => Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            AdministrativeCatalogClock.Today(new FixedTimeProvider(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture))));

    // ================================================================== QuotationHandlers.IsOneLivePerRequestConstraint

    [Theory]
    [InlineData("quotation.survey_request_id", true)]   // B: the bare prefix (SQLite constraint message)
    [InlineData("UX_QUOTATION_ONE_LIVE", false)]        // B: names are exact, case-sensitive
    [InlineData("ux_quotation_one_draft", true)]        // N
    public void IsOneLivePerRequestConstraint_recognises_only_the_live_quotation_constraints(string constraint, bool expected)
        => Assert.Equal(expected, QuotationHandlers.IsOneLivePerRequestConstraint(constraint));

    // ================================================================== QuotationOptions.Validate

    [Fact]
    public void QuotationOptions_A_every_out_of_range_setting_is_reported()
    {
        var problems = new QuotationOptions { DefaultTaxRatePercent = 21, MaxLines = 0, MaxValidityDays = 366, AutomaticValidityDays = 400 }.Validate();

        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, p => p.Contains("DefaultTaxRatePercent must be between 0 and 20 (is 21)"));
        Assert.Contains(problems, p => p.Contains("MaxLines must be between 1 and 1000 (is 0)"));
        Assert.Contains(problems, p => p.Contains("MaxValidityDays must be between 1 and 365 (is 366)"));
        Assert.Contains(problems, p => p.Contains("AutomaticValidityDays must be between 1 and MaxValidityDays (366) (is 400)"));
    }

    // ================================================================== ContentDispositionHeader.SafeFileName

    [Fact]
    public void SafeFileName_A_a_missing_name_gets_a_generic_name_with_the_canonical_extension()
        => Assert.Equal("file.pdf", ContentDispositionHeader.SafeFileName(null, "application/pdf"));
}
