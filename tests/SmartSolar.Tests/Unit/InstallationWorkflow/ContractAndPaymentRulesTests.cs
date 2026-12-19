using SmartSolar.Modules.Catalog.Constants;
using SmartSolar.Modules.CustomerContracts;
using SmartSolar.Modules.OnSiteSurveys;
using SmartSolar.Modules.Quotations;

namespace SmartSolar.Tests.Unit.InstallationWorkflow;

/// <summary>
/// Pure business rules of Flow 2 (contract and installation), tested directly: the formal Vietnamese contract template (text, parsing, money, package
/// names), the frozen payment obligations, the customer identity particulars, the 30/70 split and its allocation and summary, the payable-installment rule,
/// the deposit record, the per-panel count of a quotation and the on-site feasibility vocabulary. Each function has normal (N), abnormal (A) and boundary (B)
/// scenarios; no database is involved.
/// </summary>
public sealed class ContractAndPaymentRulesTests
{
    private static readonly InstallmentSplit Split20M = new(20_000_000m, 30m, 6_000_000m, 14_000_000m);

    private static ContractServicePackage Disaster(int panels, decimal unitPrice = 700_000m) => new()
    {
        Id = Guid.NewGuid(), Kind = ServicePackageKindNames.DisasterProtection, PackageName = "Bảo vệ thiên tai", PricingUnit = "PER_PANEL", UnitPrice = unitPrice,
        Quantity = panels, TotalAmount = unitPrice * panels, DurationMonths = 12,
    };

    // ================================================================== ContractTemplate.Terms

    [Fact]
    public void Terms_N_a_30_70_contract_states_its_total_both_installments_and_the_ten_articles()
    {
        var terms = ContractTemplate.Terms(Split20M, 20_000_000m, [], null);

        Assert.Contains("\n3.2. Tổng giá trị hợp đồng là 20.000.000 VNĐ, đã bao gồm chiết khấu và thuế (nếu có).\n", terms);
        Assert.True(ContractTemplate.HasConsolidatedPricing(terms));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(terms, "20\\.000\\.000 VNĐ"));   // the total is stated once
        Assert.DoesNotContain("cung cấp và lắp đặt", terms);
        Assert.Contains("\n– Đợt 1: Bên B thanh toán 30% giá trị hợp đồng sau khi hai bên hoàn tất ký kết. Số tiền: 6.000.000 VNĐ.\n", terms);
        Assert.Contains("\n– Đợt 2: Bên B thanh toán 70% giá trị hợp đồng còn lại sau khi xác nhận nghiệm thu hệ thống. Số tiền: 14.000.000 VNĐ.\n", terms);
        Assert.Equal(Enumerable.Range(1, 10), ContractTemplate.Parse(terms).Articles.Select(a => a.Number));
        Assert.DoesNotContain("3.3.", terms);   // no package breakdown without packages
        Assert.DoesNotContain("9.3.", terms);   // no quotation terms section without quotation terms
        Assert.EndsWith(ContractTemplate.Effectiveness, terms);
    }

    [Fact]
    public void Terms_A_packages_without_an_installation_total_and_blank_quotation_terms_never_invent_a_breakdown_or_a_section()
    {
        var terms = ContractTemplate.Terms(Split20M, installationTotal: null, [Disaster(10)], "  \r\n \n ");

        Assert.DoesNotContain("3.3.", terms);
        Assert.DoesNotContain("3.4.", terms);
        Assert.DoesNotContain("9.3.", terms);
        foreach (var obsolete in new[] { "72 giờ", "đặt cọc", "tiền phạt", "lãi suất" }) Assert.DoesNotContain(obsolete, terms);
    }

    [Fact]
    public void Terms_B_the_minimum_split_and_30000_characters_of_quotation_terms_are_stated_completely()
    {
        var lines = Enumerable.Range(1, 300).Select(i => $"{i}. Thỏa thuận số {i} giữa hai bên về thời gian thi công, vệ sinh và hoàn trả mặt bằng sau mỗi ngày làm việc.");
        var quotationTerms = string.Join("\r\n", lines) + "   ";
        Assert.True(quotationTerms.Length > 30_000);

        var terms = ContractTemplate.Terms(new InstallmentSplit(2m, 30m, 1m, 1m), 2m, [], quotationTerms);

        Assert.Contains($"9.3. Các thỏa thuận khác đã ghi trong báo giá:\n{string.Join("\n", lines)}\nĐIỀU 10.", terms);
        Assert.Contains("Số tiền: 1 VNĐ.", terms);
        Assert.Contains("3.2. Tổng giá trị hợp đồng là 2 VNĐ, đã bao gồm chiết khấu và thuế (nếu có).", terms);
    }

    [Fact]
    public void Terms_N_bundled_packages_are_broken_down_per_panel_inside_the_total()
    {
        var terms = ContractTemplate.Terms(new InstallmentSplit(57_000_000m, 30m, 17_100_000m, 39_900_000m), 50_000_000m, [Disaster(10)], null);

        // 2026-12-19: one total (installation + packages) stated once; the package is listed per panel; the installation subtotal is not repeated.
        Assert.Contains("\n3.2. Tổng giá trị hợp đồng là 57.000.000 VNĐ, đã bao gồm chiết khấu và thuế (nếu có) và các gói dịch vụ kèm theo tại khoản 3.3.\n"
            + "3.3. Gói dịch vụ kèm theo (tính theo tấm pin):\n"
            + "– Gói bảo vệ thiên tai \"Bảo vệ thiên tai\": 700.000 VNĐ/tấm pin × 10 tấm = 7.000.000 VNĐ, thời hạn 12 tháng.\n3.4. ", terms);
        Assert.Contains("3.4. Gói dịch vụ được thanh toán trong hai đợt tại Điều 4", terms);
        Assert.Contains(DisasterProtectionDisclosure.Text, terms);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(terms, "57\\.000\\.000 VNĐ"));
        foreach (var redundant in new[] { "50.000.000", "cung cấp và lắp đặt", "Tổng giá trị hợp đồng gồm" }) Assert.DoesNotContain(redundant, terms);
        Assert.True(ContractTemplate.HasConsolidatedPricing(terms));
    }

    [Fact]
    public void Pricing_A_only_the_pricing_clause_of_article_3_selects_the_single_total_layout()
    {
        var current = ContractTemplate.Terms(Split20M, 20_000_000m, [], "3.2. Tổng giá trị hợp đồng là 1 VNĐ (trích dẫn trong báo giá).");
        var consolidated = current.Split('\n').First(l => l.StartsWith(ContractTemplate.ConsolidatedTotalClause, StringComparison.Ordinal));
        // Earlier text keeps its layout even when the quotation terms quoted under article 9 contain the new wording.
        var earlier = current.Replace(consolidated + "\n", "3.2. Tổng giá trị hợp đồng: 20.000.000 VNĐ.\n");
        Assert.Contains(ContractTemplate.ConsolidatedTotalClause, earlier);
        Assert.False(ContractTemplate.HasConsolidatedPricing(earlier));
        Assert.True(ContractTemplate.HasConsolidatedPricing(current));
        foreach (var other in new[] { null, "", "ĐIỀU KHOẢN THANH TOÁN\n" + consolidated }) Assert.False(ContractTemplate.HasConsolidatedPricing(other));
    }

    // ================================================================== ContractTemplate.Parse / IsCurrent / Money / PackageName

    [Fact]
    public void Parse_N_the_generated_text_splits_into_its_preamble_and_ten_titled_articles()
    {
        var (preamble, articles) = ContractTemplate.Parse(ContractTemplate.Terms(Split20M, 20_000_000m, [], "Bảo hành mở rộng theo báo giá."));

        Assert.Equal("CĂN CỨ PHÁP LÝ", preamble[0]);
        Assert.Equal(2, preamble.Count);
        Assert.Equal(ContractTemplate.ArticleTitles.OrderBy(t => t.Key).Select(t => (t.Key, t.Value)), articles.Select(a => (a.Number, a.Title)));
        Assert.Equal(["9.1", "9.2", "9.3", "Bảo"], articles[8].Lines.Select(l => l.Split(' ')[0].TrimEnd('.')));
        Assert.Equal([ContractTemplate.Effectiveness], articles[9].Lines);
    }

    [Fact]
    public void Parse_A_text_without_article_headings_or_with_malformed_headings_has_no_articles()
    {
        var (preamble, articles) = ContractTemplate.Parse("Điều khoản thanh toán\nĐIỀU X. KHÔNG PHẢI ĐIỀU\nĐiều 3. viết thường\nĐIỀU 4 THIẾU DẤU CHẤM");

        Assert.Empty(articles);
        Assert.Equal(4, preamble.Count);
    }

    [Fact]
    public void Parse_B_windows_line_endings_trailing_spaces_blank_lines_and_a_final_empty_article_are_handled()
    {
        var (preamble, articles) = ContractTemplate.Parse("Mở đầu   \r\n\r\nĐIỀU 1. ĐỐI TƯỢNG\r\n1.1. Nội dung.  \r\n\r\nĐIỀU 2. TRỐNG");

        Assert.Equal(["Mở đầu"], preamble);
        Assert.Equal([(1, "ĐỐI TƯỢNG", 1), (2, "TRỐNG", 0)], articles.Select(a => (a.Number, a.Title, a.Lines.Count)));
        Assert.Equal("1.1. Nội dung.", articles[0].Lines[0]);
    }

    [Theory]
    [InlineData(null, false)]                                                        // A: no text
    [InlineData("ĐIỀU KHOẢN THANH TOÁN\n1. Tổng giá trị hợp đồng", false)]          // A: an earlier template (historical)
    [InlineData("ĐIỀU 7. QUYỀN VÀ NGHĨA VỤ CỦA BÊN A", true)]                         // B: the marker line alone
    [InlineData("ĐIỀU 7. QUYỀN VÀ NGHĨA VỤ CỦA BÊN B", false)]                        // B: a near miss
    public void IsCurrent_only_the_current_template_marker_selects_the_article_layout(string? terms, bool expected)
        => Assert.Equal(expected, ContractTemplate.IsCurrent(terms));

    [Fact]
    public void IsCurrent_N_every_generated_text_is_current()
        => Assert.True(ContractTemplate.IsCurrent(ContractTemplate.Terms(Split20M, 20_000_000m, [], null)));

    [Theory]
    [InlineData(1_234_567, "1.234.567 VNĐ")]              // N
    [InlineData(0, "0 VNĐ")]                              // B: zero
    [InlineData(999_999_999_999, "999.999.999.999 VNĐ")]  // B: the largest quotation amount
    [InlineData(-5_000, "-5.000 VNĐ")]                    // A: a negative amount is shown as is, never hidden
    public void Money_formats_whole_VND_with_Vietnamese_grouping(double amount, string expected)
        => Assert.Equal(expected, ContractTemplate.Money((decimal)amount));

    [Theory]
    [InlineData("DISASTER_PROTECTION", "Gói bảo vệ thiên tai")]   // N
    [InlineData("MAINTENANCE", "Gói bảo trì")]                    // N (historical bundles)
    [InlineData("WARRANTY_EXTENSION", "Gói dịch vụ")]             // A: a kind with no contract wording
    [InlineData("", "Gói dịch vụ")]                               // B: empty kind
    [InlineData("disaster_protection", "Gói dịch vụ")]            // B: kinds are exact codes
    public void PackageName_names_bundled_packages_in_Vietnamese(string kind, string expected)
        => Assert.Equal(expected, ContractTemplate.PackageName(kind));

    // ================================================================== PaymentDueRules.For (frozen payment obligations)

    [Theory]
    [InlineData("DEPOSIT", true, 72, "AFTER_BOTH_SIGNATURES", "Sau khi hai bên hoàn tất ký kết hợp đồng")]                                     // N
    [InlineData("BALANCE", true, 72, "WITHIN_HOURS_AFTER_ACCEPTANCE", "Sau khi Bên B xác nhận nghiệm thu hệ thống")]                          // N
    [InlineData("BALANCE", true, 1, "WITHIN_HOURS_AFTER_ACCEPTANCE", "Sau khi Bên B xác nhận nghiệm thu hệ thống")]                           // B: 1 hour
    [InlineData("BALANCE", true, 720, "WITHIN_HOURS_AFTER_ACCEPTANCE", "Sau khi Bên B xác nhận nghiệm thu hệ thống")]                         // B: 30 days
    [InlineData("DEPOSIT", false, 72, "AFTER_BOTH_SIGNATURES", "Sau khi khách hàng ký và đại diện có thẩm quyền của SmartSolar ký xác nhận hợp đồng")] // historical
    [InlineData("BALANCE", false, 72, "WITHIN_HOURS_AFTER_ACCEPTANCE", "Sau khi khách hàng nghiệm thu công trình")]                          // historical
    [InlineData("SURCHARGE", true, 72, null, null)]                                                                                         // A: unknown kind
    public void PaymentDueRules_freeze_the_contract_wording_without_any_hour_count(string kind, bool currentTemplate, int hours, string? rule, string? text)
    {
        var obligation = PaymentDueRules.For(new ContractInstallment { Sequence = 2, Kind = kind, Amount = 14_000_000m }, hours, currentTemplate);

        Assert.Equal((2, kind, 14_000_000m, rule, text), (obligation.Sequence, obligation.Kind, obligation.Amount, obligation.DueRule, obligation.DueText));
        Assert.DoesNotContain("giờ", obligation.DueText ?? "");
    }

    // ================================================================== ContractCustomerIdentity

    [Theory]
    [InlineData("001099012346", "001099012346")]       // N
    [InlineData(" 001 099 012 346 ", "001099012346")]  // B: spaces removed, leading zeros kept
    [InlineData("00109901234", null)]                  // B: 11 digits
    [InlineData("0010990123467", null)]                // B: 13 digits
    [InlineData("00109901234A", null)]                 // A: not digits
    [InlineData("001-099-012-346", null)]              // A: separators other than spaces
    [InlineData(null, null)]                           // A: missing
    public void Normalize_accepts_exactly_12_digits(string? value, string? expected)
        => Assert.Equal(expected, ContractCustomerIdentity.Normalize(value));

    [Theory]
    [InlineData("{\"identityNumber\":\"001099012346\"}", "001099012346")]                          // N
    [InlineData("{\"CitizenId\":\" 079201000123 \"}", "079201000123")]                              // N: older key, any case, trimmed
    [InlineData("{\"idNumber\":\"111\",\"identityNumber\":\"222\"}", "222")]                        // B: the canonical key wins
    [InlineData("{\"identityNumber\":\"\"}", null)]                                                 // B: empty value
    [InlineData("{\"identityNumber\":79201000123}", null)]                                          // A: not a string
    [InlineData("[\"001099012346\"]", null)]                                                       // A: not an object
    [InlineData("{broken", null)]                                                                   // A: invalid JSON
    [InlineData("  ", null)]                                                                        // A: blank
    public void IdentityNumber_reads_the_supplement_json(string json, string? expected)
        => Assert.Equal(expected, ContractCustomerIdentity.IdentityNumber(json));

    [Theory]
    [InlineData("{\"customerName\":\"  Nguyễn Văn An \"}", "Nguyễn Văn An")]   // N
    [InlineData("{\"customerName\":\"   \"}", null)]                          // B: whitespace only
    [InlineData("{\"fullName\":\"Nguyễn Văn An\"}", null)]                    // B: only the account name is used
    [InlineData("{\"customerName\":42}", null)]                               // A: not a string
    [InlineData("\"Nguyễn Văn An\"", null)]                                   // A: not an object
    [InlineData("{oops", null)]                                               // A: invalid JSON
    [InlineData(null, null)]                                                  // A: no snapshot
    public void FullName_comes_only_from_the_customer_snapshot(string? snapshot, string? expected)
        => Assert.Equal(expected, ContractCustomerIdentity.FullName(snapshot));

    [Theory]
    [InlineData("identityNumber", true)]
    [InlineData("CITIZENIDNUMBER", true)]   // B: case-insensitive
    [InlineData("taxCode", false)]          // A: a corporate particular is not an identity key
    [InlineData("", false)]                 // A
    public void IsIdentityKey_recognises_the_identity_aliases(string key, bool expected)
        => Assert.Equal(expected, ContractCustomerIdentity.IsIdentityKey(key));

    // ================================================================== PaymentPlanCalculator

    [Theory]
    [InlineData(1)]        // B: below the 2 VND minimum
    [InlineData(0)]        // A
    [InlineData(-100)]     // A
    [InlineData(1000.5)]   // A: not a whole VND amount
    public void Split_refuses_totals_that_cannot_be_split_30_70(double total)
        => Assert.Null(PaymentPlanCalculator.Split((decimal)total));

    [Theory]
    [InlineData(2, 1, 1)]                       // B: the minimum total
    [InlineData(3, 1, 2)]                       // B: 0.9 rounds to 1
    [InlineData(57_000_000, 17_100_000, 39_900_000)]   // N
    public void Split_N_B_deposit_and_balance_are_whole_VND_and_sum_to_the_total(double total, double deposit, double balance)
    {
        var split = PaymentPlanCalculator.Split((decimal)total)!;
        Assert.Equal(((decimal)deposit, (decimal)balance, 30m), (split.Deposit, split.Balance, split.DepositPercent));
        Assert.Equal(split.Total, split.Deposit + split.Balance);
    }

    [Theory]
    [InlineData(7_000_000, 2_100_000)]   // N
    [InlineData(5, 2)]                   // B: 1.5 rounds away from zero
    [InlineData(0, 0)]                   // B
    public void DepositShare_is_30_percent_rounded_like_the_split(double component, double expected)
        => Assert.Equal((decimal)expected, PaymentPlanCalculator.DepositShare((decimal)component));

    [Fact]
    public void Allocate_A_refuses_packages_larger_than_an_installment_instead_of_a_negative_installation_share()
        => Assert.Null(PaymentPlanCalculator.Allocate(PaymentPlanCalculator.Split(100m)!, [(ServicePackageKindNames.DisasterProtection, 1_000m)]));

    [Fact]
    public void Allocate_B_packages_equal_to_the_whole_contract_leave_a_zero_installation_share()
    {
        var allocation = PaymentPlanCalculator.Allocate(PaymentPlanCalculator.Split(1_000m)!, [(ServicePackageKindNames.DisasterProtection, 1_000m)])!;

        Assert.Equal([(1, 300m, 0m, 300m), (2, 700m, 0m, 700m)], allocation.Select(a => (a.Sequence, a.Amount, a.Installation, a.DisasterPackages)));
    }

    private static ContractInstallment Installment(int sequence, string status, DateTimeOffset? dueAt = null, decimal amount = 0m) => new()
    {
        Sequence = sequence, Kind = sequence == 1 ? InstallmentKinds.Deposit : InstallmentKinds.Balance, Status = status, DueAt = dueAt, Amount = amount,
    };

    [Fact]
    public void Summarize_A_an_overdue_balance_is_reported_and_the_contract_is_not_fully_paid()
    {
        var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var summary = PaymentPlanCalculator.Summarize(20_000_000m,
            [Installment(1, InstallmentStatuses.Paid, amount: 6_000_000m), Installment(2, InstallmentStatuses.Due, now.AddMinutes(-1), 14_000_000m)], now);

        Assert.Equal((6_000_000m, 14_000_000m, true, false, true, now.AddMinutes(-1)),
            (summary.Paid, summary.Outstanding, summary.DepositPaid, summary.FullyPaid, summary.Overdue, summary.NextDueAt));
    }

    [Fact]
    public void Summarize_B_due_exactly_now_is_not_overdue_no_installment_is_not_fully_paid_and_outstanding_never_goes_negative()
    {
        var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

        Assert.False(PaymentPlanCalculator.Summarize(100m, [Installment(2, InstallmentStatuses.Due, now, 70m)], now).Overdue);
        var empty = PaymentPlanCalculator.Summarize(100m, [], now);
        Assert.Equal((0m, 100m, false, false), (empty.Paid, empty.Outstanding, empty.DepositPaid, empty.FullyPaid));
        var overpaid = PaymentPlanCalculator.Summarize(100m, [Installment(1, InstallmentStatuses.Paid, amount: 150m)], now);
        Assert.Equal((150m, 0m, true), (overpaid.Paid, overpaid.Outstanding, overpaid.FullyPaid));
    }

    [Fact]
    public void ModernizeLegacyClauses_A_text_without_the_old_payment_heading_including_the_current_template_is_never_changed()
    {
        const string custom = "Điều khoản do kỹ thuật viên ghi: thi công vào cuối tuần.";
        var current = ContractTemplate.Terms(Split20M, 20_000_000m, [], null);

        Assert.Same(custom, PaymentPlanCalculator.ModernizeLegacyClauses(custom));
        Assert.Equal(current, PaymentPlanCalculator.ModernizeLegacyClauses(current));
    }

    [Theory]
    [InlineData(1)]     // B
    [InlineData(72)]    // N
    [InlineData(999)]   // B
    public void ModernizeLegacyClauses_B_any_earlier_hour_count_is_removed_and_the_legal_basis_is_added_once(int hours)
    {
        var legacy = "ĐIỀU KHOẢN THANH TOÁN (PAYMENT_30_70_V2)\n1. Tổng giá trị hợp đồng: 20,000,000 VND, thanh toán 2 đợt.\n"
                     + $"3. Đợt 2 (70%): 14,000,000 VND, thanh toán trong vòng {hours} giờ kể từ khi khách hàng nghiệm thu công trình trên hệ thống.";

        var modern = PaymentPlanCalculator.ModernizeLegacyClauses(legacy);

        Assert.Contains("3. Đợt 2 – 70% còn lại: 14,000,000 VND, thanh toán sau khi khách hàng nghiệm thu công trình.", modern);
        Assert.DoesNotContain("giờ", modern);
        Assert.DoesNotContain("PAYMENT_30_70_V2", modern);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(modern, "CĂN CỨ PHÁP LÝ"));
        Assert.Equal(modern, PaymentPlanCalculator.ModernizeLegacyClauses(modern));
    }

    [Fact]
    public void Allocate_N_each_installment_carries_30_70_of_the_package_and_the_installation_absorbs_the_rest()
    {
        var allocation = PaymentPlanCalculator.Allocate(PaymentPlanCalculator.Split(57_000_000m)!, [(ServicePackageKindNames.DisasterProtection, 7_000_000m)])!;

        Assert.Equal([(1, 17_100_000m, 15_000_000m, 2_100_000m), (2, 39_900_000m, 35_000_000m, 4_900_000m)],
            allocation.Select(a => (a.Sequence, a.Amount, a.Installation, a.DisasterPackages)));
        Assert.Equal(57_000_000m, allocation.Sum(a => a.Installation + a.DisasterPackages + a.MaintenancePackages));
    }

    [Fact]
    public void Summarize_N_a_paid_deposit_with_the_balance_waiting_for_acceptance_is_not_overdue_and_has_no_due_date()
    {
        var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
        var summary = PaymentPlanCalculator.Summarize(20_000_000m,
            [Installment(1, InstallmentStatuses.Paid, amount: 6_000_000m), Installment(2, InstallmentStatuses.Pending, amount: 14_000_000m)], now);

        Assert.Equal((20_000_000m, 6_000_000m, 14_000_000m, true, false, false, (DateTimeOffset?)null),
            (summary.Total, summary.Paid, summary.Outstanding, summary.DepositPaid, summary.FullyPaid, summary.Overdue, summary.NextDueAt));
    }

    // ================================================================== ContractStatuses.IsReadyForInstallation

    [Theory]
    [InlineData("SIGNED", "DEPOSIT_30_BALANCE_70", "APPROVED", true, true)]     // N: V4 contract, deposit received
    [InlineData("PAID", null, null, false, true)]                                // N: historical full payment
    [InlineData("SIGNED", "DEPOSIT_30_BALANCE_70", null, false, true)]          // B: V3 contract signed without the V4 review (deposit paid before signing)
    [InlineData("SIGNED", "DEPOSIT_30_BALANCE_70", "APPROVED", false, false)]   // A: both signatures but no deposit yet
    [InlineData("SIGNED", null, null, true, false)]                              // A: a historical contract must be fully paid
    [InlineData("PENDING_REVIEW", "DEPOSIT_30_BALANCE_70", "PENDING_REVIEW", true, false)]   // A: not countersigned
    public void IsReadyForInstallation_requires_the_signed_contract_and_its_deposit(string status, string? plan, string? review, bool depositPaid, bool expected)
        => Assert.Equal(expected, ContractStatuses.IsReadyForInstallation(status, plan, review, depositPaid ? DateTimeOffset.UnixEpoch : null));

    // ================================================================== ContractCustomerIdentity.IdentityNumber(JsonElement)

    [Theory]
    [InlineData("{\"identityNumber\":\"001099012346\"}", "001099012346")]                // N
    [InlineData("{\"IDNUMBER\":\"001099012346\"}", "001099012346")]                      // B: any case of an older key
    [InlineData("{\"identityDocumentNumber\":\"   \"}", "")]                             // B: whitespace is trimmed to empty, never invented
    [InlineData("{\"taxCode\":\"0312345678\"}", null)]                                     // A: a corporate particular is not an identity
    [InlineData("42", null)]                                                                // A: not an object
    public void IdentityNumber_reads_the_frozen_supplement_element(string json, string? expected)
        => Assert.Equal(expected, ContractCustomerIdentity.IdentityNumber((System.Text.Json.JsonElement?)System.Text.Json.JsonDocument.Parse(json).RootElement.Clone()));

    [Fact]
    public void IdentityNumber_A_no_supplement_has_no_identity_number()
        => Assert.Null(ContractCustomerIdentity.IdentityNumber((System.Text.Json.JsonElement?)null));

    // ================================================================== ContractHandlers.CanonicalHash (signed content integrity)

    private static CustomerContract Hashable(string? terms) => new()
    {
        ContractNumber = "HD-20261214-ABC123", Version = 1, QuotationId = Guid.Parse("11111111-1111-1111-1111-111111111111"), QuotationVersion = 2, Currency = "VND",
        TotalAmount = 20_000_000m, PricingSnapshot = "{\"totalAmount\":20000000}", CustomerSnapshot = "{\"customerName\":\"Nguyễn Văn An\"}", Terms = terms,
        WarrantyMonths = 24,
    };

    [Fact]
    public void CanonicalHash_A_one_changed_character_anywhere_in_a_long_contract_text_changes_the_hash()
    {
        var terms = ContractTemplate.Terms(Split20M, 20_000_000m, [], new string('a', 25_000));
        var tampered = terms[..^1] + "x";

        Assert.Equal(ContractHandlers.CanonicalHash(Hashable(terms)), ContractHandlers.CanonicalHash(Hashable(terms)));
        Assert.NotEqual(ContractHandlers.CanonicalHash(Hashable(terms)), ContractHandlers.CanonicalHash(Hashable(tampered)));
        Assert.Matches("^[0-9a-f]{64}$", ContractHandlers.CanonicalHash(Hashable(terms)));
    }

    // ================================================================== ContractPresentation

    [Theory]
    [InlineData(2, "INSTALLATION_ACCEPTANCE", "02 tháng kể từ ngày nghiệm thu công trình")]   // N
    [InlineData(12, "HANDOVER", "12 tháng kể từ ngày bàn giao công trình")]                   // N
    [InlineData(0, "INSTALLATION_ACCEPTANCE", "00 tháng kể từ ngày nghiệm thu công trình")]   // B: zero months
    [InlineData(120, "HANDOVER", "120 tháng kể từ ngày bàn giao công trình")]                 // B: three digits
    [InlineData(2, "SOMETHING_ELSE", "02 tháng kể từ thời điểm bắt đầu bảo hành của thiết bị")]   // A: unknown rule said plainly
    public void PeriodFrom_states_a_period_from_its_start_rule(int months, string? rule, string expected)
        => Assert.Equal(expected, ContractPresentation.PeriodFrom(months, rule));

    /// <summary>
    /// DEFECT-01 regression (fixed 2026-12-14): a warranty snapshot without a start rule (<c>contract_warranty_item.start_rule</c> is nullable) is stated with the
    /// plain unknown-rule wording, never as "02 tháng -" and never with an invented start date.
    /// </summary>
    [Theory]
    [InlineData(null)]   // A: no start rule recorded
    [InlineData("")]     // B: empty
    [InlineData("   ")]  // B: whitespace only
    public void PeriodFrom_A_a_missing_start_rule_is_stated_plainly(string? rule)
        => Assert.Equal("02 tháng kể từ thời điểm bắt đầu bảo hành của thiết bị", ContractPresentation.PeriodFrom(2, rule));

    [Theory]
    [InlineData("General Director", "Tổng giám đốc")]           // N
    [InlineData("  general   DIRECTOR ", "Tổng giám đốc")]     // B: spacing and case
    [InlineData("Giám đốc kỹ thuật ", "Giám đốc kỹ thuật")]    // N: any other title as entered
    [InlineData(null, "Đại diện SmartSolar")]                   // A: no title
    [InlineData("   ", "Đại diện SmartSolar")]                  // A: blank title
    public void SignatoryTitle_shows_the_signatory_title_in_Vietnamese(string? title, string expected)
        => Assert.Equal(expected, ContractPresentation.SignatoryTitle(title));

    // ================================================================== InstallmentPaymentHandlers.PayableProblem

    [Theory]
    [InlineData("DEPOSIT", "DUE", "SIGNED", "APPROVED", null)]                                       // N: V4 deposit after both signatures
    [InlineData("BALANCE", "DUE", "SIGNED", "APPROVED", null)]                                       // N: balance after acceptance
    [InlineData("DEPOSIT", "DUE", "DRAFT", null, null)]                                              // N: historical deposit before the paper signature
    [InlineData("BALANCE", "PENDING", "SIGNED", "APPROVED", "accepts the installation")]             // A: not opened yet
    [InlineData("DEPOSIT", "PAID", "SIGNED", "APPROVED", "is PAID; it is not payable")]               // A: duplicate payment
    [InlineData("DEPOSIT", "DUE", "PENDING_REVIEW", "PENDING_REVIEW", "Manager has countersigned")] // A: only the customer signed
    [InlineData("DEPOSIT", "DUE", "SIGNED", "PENDING_REVIEW", "Manager has countersigned")]         // B: signed but not approved
    [InlineData("DEPOSIT", "DUE", "ISSUED", null, "before the paper signature")]                     // A: historical deposit after issue
    [InlineData("BALANCE", "DUE", "PAID", "APPROVED", "paper contract is signed")]                   // B: contract already fully paid
    public void PayableProblem_opens_each_installment_only_in_its_contract_state(string kind, string status, string contractStatus, string? review, string? problem)
    {
        var contract = new CustomerContract { Status = contractStatus, TechnicalReviewStatus = review };
        var result = InstallmentPaymentHandlers.PayableProblem(contract, new ContractInstallment { Sequence = kind == "DEPOSIT" ? 1 : 2, Kind = kind, Status = status });

        if (problem is null) Assert.Null(result);
        else Assert.Contains(problem, result);
    }

    // ================================================================== ContractStatuses.RecordDepositPaid

    [Fact]
    public void RecordDepositPaid_N_takes_the_paid_deposit_time_and_B_falls_back_to_its_update_time()
    {
        var paidAt = new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero);
        var withTime = new CustomerContract();
        ContractStatuses.RecordDepositPaid(withTime, [new ContractInstallment { Kind = InstallmentKinds.Deposit, Status = InstallmentStatuses.Paid, PaidAt = paidAt }]);
        Assert.Equal(paidAt, withTime.DepositPaidAt);

        var withoutTime = new CustomerContract();
        ContractStatuses.RecordDepositPaid(withoutTime,
            [new ContractInstallment { Kind = InstallmentKinds.Deposit, Status = InstallmentStatuses.Paid, PaidAt = null, UpdatedAt = paidAt.AddHours(1) }]);
        Assert.Equal(paidAt.AddHours(1), withoutTime.DepositPaidAt);
    }

    [Fact]
    public void RecordDepositPaid_A_an_unpaid_deposit_records_nothing_and_an_existing_time_is_never_overwritten()
    {
        var unpaid = new CustomerContract();
        ContractStatuses.RecordDepositPaid(unpaid, [new ContractInstallment { Kind = InstallmentKinds.Deposit, Status = InstallmentStatuses.Due },
            new ContractInstallment { Kind = InstallmentKinds.Balance, Status = InstallmentStatuses.Paid, PaidAt = DateTimeOffset.UnixEpoch }]);
        Assert.Null(unpaid.DepositPaidAt);

        var recorded = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var already = new CustomerContract { DepositPaidAt = recorded };
        ContractStatuses.RecordDepositPaid(already, [new ContractInstallment { Kind = InstallmentKinds.Deposit, Status = InstallmentStatuses.Paid, PaidAt = recorded.AddDays(5) }]);
        Assert.Equal(recorded, already.DepositPaidAt);
    }

    // ================================================================== QuotationPackageRules.PanelCount

    private static QuotationLine Line(decimal quantity, string? type, bool catalog = true)
        => new() { ProductId = catalog ? Guid.NewGuid() : null, Name = "Line", Unit = "PCS", Quantity = quantity, Description = type };

    [Fact]
    public void PanelCount_N_sums_every_catalog_panel_line_and_ignores_other_products()
        => Assert.Equal((10, (string?)null), QuotationPackageRules.PanelCount([Line(6m, ProductTypes.SolarPanel), Line(4m, ProductTypes.SolarPanel), Line(1m, ProductTypes.Inverter)]));

    [Fact]
    public void PanelCount_A_a_fractional_number_of_panels_is_refused()
    {
        var (count, problem) = QuotationPackageRules.PanelCount([Line(2.5m, ProductTypes.SolarPanel)]);
        Assert.Equal(0, count);
        Assert.Contains("whole number of physical panels", problem);
    }

    [Fact]
    public void PanelCount_B_no_panel_line_and_a_custom_line_without_a_catalog_product_count_zero()
        => Assert.Equal((0, (string?)null), QuotationPackageRules.PanelCount([Line(5m, ProductTypes.SolarPanel, catalog: false), Line(1m, ProductTypes.Inverter)]));

    // ================================================================== on-site feasibility (OnSiteSurveyVocabulary, SurveyConclusion)

    [Theory]
    [InlineData("SUITABLE", "SUITABLE", "SUITABLE", "FEASIBLE")]                     // N
    [InlineData(" suitable ", "Suitable", "SUITABLE ", "FEASIBLE")]                  // B: case and spaces
    [InlineData("NOT_SUITABLE", null, null, "NOT_FEASIBLE")]                         // A: one failed criterion is enough
    [InlineData("SUITABLE", "SUITABLE", "NOT_SUITABLE", "NOT_FEASIBLE")]             // A
    [InlineData("SUITABLE", "SUITABLE", null, null)]                                 // B: incomplete
    [InlineData("SUITABLE", "SUITABLE_WITH_CONDITIONS", "SUITABLE", null)]           // A: historical conditional value is never feasible
    public void DeriveFeasibility_follows_the_three_criteria(string? fire, string? structural, string? electrical, string? expected)
        => Assert.Equal(expected, OnSiteSurveyVocabulary.DeriveFeasibility(fire, structural, electrical));

    [Theory]
    [InlineData("SUITABLE", "SUITABLE", "SUITABLE", "")]                                                    // N: none failed
    [InlineData("not_suitable", "SUITABLE", null, "fireSafetySuitability")]                                 // B: case-insensitive
    [InlineData("NOT_SUITABLE", "NOT_SUITABLE", "NOT_SUITABLE", "fireSafetySuitability,structuralSuitability,electricalSuitability")]   // A
    public void FailedCriteria_lists_the_criteria_assessed_not_suitable_in_display_order(string? fire, string? structural, string? electrical, string expected)
        => Assert.Equal(expected, string.Join(",", OnSiteSurveyVocabulary.FailedCriteria(fire, structural, electrical).Select(c => c.Criterion)));

    [Fact]
    public void NotFeasibleMessage_N_names_the_failed_criteria_and_the_reason_B_is_capped_at_500_characters_A_without_criteria_keeps_the_reason()
    {
        var failed = OnSiteSurveyVocabulary.FailedCriteria("NOT_SUITABLE", "SUITABLE", "SUITABLE");
        Assert.Equal("Kết quả khảo sát cho thấy địa điểm chưa đủ điều kiện lắp đặt hệ thống điện mặt trời. Tiêu chí chưa đạt: Phòng cháy chữa cháy. Lý do: Không có lối thoát hiểm.",
            OnSiteSurveyVocabulary.NotFeasibleMessage(failed, "  Không có lối thoát hiểm. "));

        var capped = OnSiteSurveyVocabulary.NotFeasibleMessage(failed, new string('x', 600));
        Assert.Equal(500, capped.Length);
        Assert.EndsWith("...", capped);

        Assert.Equal("Kết quả khảo sát cho thấy địa điểm chưa đủ điều kiện lắp đặt hệ thống điện mặt trời. Lý do: Mái tôn mục.",
            OnSiteSurveyVocabulary.NotFeasibleMessage([], "Mái tôn mục."));
    }

    [Theory]
    [InlineData("FEASIBLE", "Đủ điều kiện lắp đặt")]
    [InlineData("NOT_FEASIBLE", "Không đủ điều kiện lắp đặt")]
    [InlineData("FEASIBLE_WITH_CONDITIONS", "Đủ điều kiện lắp đặt, kèm điều kiện")]   // B: historical value
    [InlineData(null, "Chưa có kết luận")]                                            // A
    [InlineData("MAYBE", "Chưa có kết luận")]                                         // A
    public void FeasibilityLabel_shows_the_customer_facing_conclusion(string? feasibility, string expected)
        => Assert.Equal(expected, OnSiteSurveyVocabulary.FeasibilityLabel(feasibility));

    private static SurveyConclusion Conclusion(string status = "COMPLETED", string? feasibility = "FEASIBLE", string? structural = "SUITABLE",
        string? electrical = "SUITABLE", decimal? area = 80m, string? reasons = null)
        => new(Guid.NewGuid(), 1, status, feasibility, DateTimeOffset.UnixEpoch, Guid.NewGuid(), "FLAT", "CONCRETE", "GOOD", area, 10m, 180m, null, null, null, null,
            StructuralSuitability: structural, ElectricalSuitability: electrical, FeasibilityReasons: reasons);

    [Fact]
    public void MissingAssessment_N_a_completed_feasible_survey_misses_nothing()
        => Assert.Empty(Conclusion().MissingAssessment());

    [Fact]
    public void MissingAssessment_A_an_unfinished_survey_lists_every_missing_assessment()
        => Assert.Equal(["survey completion", "installationFeasibility", "structuralSuitability", "electricalSuitability", "usableAreaM2"],
            Conclusion("IN_PROGRESS", null, null, null, null).MissingAssessment());

    [Fact]
    public void MissingAssessment_B_not_feasible_needs_a_non_blank_reason_and_a_zero_area_is_a_measured_value()
    {
        Assert.Equal(["feasibilityReasons"], Conclusion(feasibility: "NOT_FEASIBLE", reasons: "   ").MissingAssessment());
        Assert.Empty(Conclusion(feasibility: "NOT_FEASIBLE", reasons: "Mái yếu").MissingAssessment());
        Assert.Empty(Conclusion(area: 0m).MissingAssessment());
    }
}
