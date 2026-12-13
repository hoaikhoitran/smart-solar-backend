# SmartSolar Backend: Unit Test Final Audit

| | |
|---|---|
| Repository / branch | `hoaikhoitran/smart-solar-backend` / `release/final-coding` |
| Baseline commit | `17bde5fac5bdd9be08d3495a97d8b4c66a3bfefe` |
| Final commit | the commit that adds this report. It changes test code only, with parent `17bde5f`; no production code, API, schema or migration changed |
| Unit scope | namespace `SmartSolar.Tests.Unit.*` in `tests/SmartSolar.Tests/SmartSolar.Tests.csproj` (SQLite in-memory, no external services) |
| Integration / E2E | `SmartSolar.Tests.Integration.*` and `SmartSolar.Tests.EndToEnd.*` were **not** run and are not counted here |

## 1. Execution results (measured from TRX; every Theory row counted)

| | Discovered | Passed | Failed | Skipped |
|---|---|---|---|---|
| Baseline (`17bde5f`) | **1,681** | 1,679 | 2 | 0 |
| Final | **1,680** | 1,679 | 1 | 0 |

The final count is 1 below the baseline. Per module (baseline → final):

| Module | Baseline | Final | Final passed / failed |
|---|---|---|---|
| AdministrativeUnits | 18 | 18 | 18 / 0 |
| AfterSales | 129 | 136 | 136 / 0 |
| Catalog | 159 | 159 | 159 / 0 |
| Common | 4 | 4 | 4 / 0 |
| Email | 52 | 52 | 52 / 0 |
| ExternalProviders | 28 | 28 | 28 / 0 |
| Files | 55 | 55 | 55 / 0 |
| Identity | 90 | 86 | 86 / 0 |
| InstallationWorkflow | 407 | 409 | 408 / **1** |
| IotMonitoring | 21 | 21 | 21 / 0 |
| KnowledgeBase | 94 | 94 | 94 / 0 |
| Paging | 15 | 15 | 15 / 0 |
| Persistence | 25 | 25 | 25 / 0 |
| PreSurvey | 150 | 144 | 144 / 0 |
| Realtime | 11 | 11 | 11 / 0 |
| Scheduling | 170 | 170 | 170 / 0 |
| SolarSimulation | 228 | 228 | 228 / 0 |
| SystemSettings | 25 | 25 | 25 / 0 |

Commands (the environment has no database, broker, Redis or S3 variables):

```
dotnet test tests/SmartSolar.Tests/SmartSolar.Tests.csproj -c Release --filter "FullyQualifiedName~SmartSolar.Tests.Unit." \
  --logger "trx;LogFileName=unit-baseline.trx"   # before the changes, at 17bde5f
dotnet test tests/SmartSolar.Tests/SmartSolar.Tests.csproj -c Release --filter "FullyQualifiedName~SmartSolar.Tests.Unit." \
  --logger "trx;LogFileName=unit-final.trx"      # after the changes
```

The TRX files were written to the local results directory (`…/scratchpad/audit-unit/unit-baseline.trx`, `unit-final.trx`; temporary). A durable per-test copy (test, outcome, duration) of both runs is in [`unit-test-results/unit-baseline.csv`](unit-test-results/unit-baseline.csv) and [`unit-test-results/unit-final.csv`](unit-test-results/unit-final.csv).

## 2. Failures

| Test | Baseline | Final | Classification | Evidence |
|---|---|---|---|---|
| `PerPanelServicePackageTests.TC21_TC22_retail_top_up…` | Failed | **Replaced → Passed** | Outdated test expectation | It bought the **retired** per-panel MAINTENANCE package and expected `SERVICE_SUBSCRIPTION_OVERLAP`. The current code refuses a fully covered contract earlier, with `SERVICE_PANEL_SELECTION_VALIDATION_FAILED` (`availableUnits: 0`). Rewritten to the current rules (§4) |
| `PerPanelServicePackageTests.TC24_a_panel_claim_is_assessed_only_under_the_term_that_covers_that_panel` | Failed | **Resolved → Passed** (renamed `TC22_TC24_…`, §8) | Production defect (business-rule conflict) | Owner decision 2026-12-13: disaster protection covers every eligible panel. The full-contract check added in `1cc8805` and removed in `45e0452` is restored (adapted) in the purchase plan, checkout and settlement. The test was not weakened; its partial-selection assertion is kept and extended |

## 3. N / A / B coverage per module

These are method-level counts. A method can carry several categories, and the counts come from an automated classifier, so they are **approximate**:
- **A:** an asserted error code, exception, refusal, or a negative name.
- **B:** a boundary keyword or a boundary value in the name or rows (limits, exact, expiry, `±0.0001`, `1001`, …).
- **N:** a success or value assertion.

Every one of the 1,384 methods was scanned by this classifier. The priority functions in §5 were read and classified by hand.

| Module | Methods | Rows | N | A | B |
|---|---|---|---|---|---|
| AdministrativeUnits | 18 | 18 | 15 | 12 | 1 |
| AfterSales | 126 | 136 | 123 | 99 | 12 |
| Catalog | 96 | 156 | 61 | 36 | 10 |
| Common | 4 | 4 | 0 | 0 | 0 |
| Email | 26 | 52 | 19 | 9 | 1 |
| ExternalProviders | 24 | 28 | 20 | 8 | 3 |
| Files | 35 | 55 | 26 | 22 | 1 |
| Identity | 79 | 86 | 67 | 48 | 8 |
| InstallationWorkflow | 374 | 409 | 342 | 302 | 30 |
| IotMonitoring | 16 | 21 | 16 | 12 | 0 |
| KnowledgeBase | 75 | 94 | 72 | 43 | 12 |
| Paging | 6 | 15 | 6 | 3 | 0 |
| Persistence | 25 | 25 | 20 | 11 | 3 |
| PreSurvey | 99 | 144 | 79 | 45 | 9 |
| Realtime | 11 | 11 | 9 | 6 | 1 |
| Scheduling | 161 | 170 | 145 | 100 | 28 |
| SolarSimulation | 193 | 222 | 133 | 66 | 44 |
| SystemSettings | 16 | 25 | 15 | 8 | 2 |

**Not applicable:**
- `Common` (4) tests structural helpers (result envelope and similar), which have no business N/A/B dimension.
- `Paging` and `IotMonitoring` have no meaningful boundary category beyond the validated page and value ranges already listed as A rows.

## 4. Changes (test code only)

| Change | Tests | Category effect | Reason |
|---|---|---|---|
| **Removed (duplicate)** | `EmailVerificationTokenFactoryTests.Create_returns_a_url_safe_raw_token_of_32_bytes`, `…Create_returns_a_different_token_each_time` | −2 N | The factory only wraps `SecureTokenFactory`; identical assertions exist in `SecurityPrimitivesTests`. The wrapper-specific hash test is kept |
| **Removed (duplicate)** | `AbsoluteSessionLifetimeTests.Logout_and_revocation_still_end_the_session_at_once` | −1 A | Same scenario as `RefreshAndLogoutHandlerTests.Logout_revokes_the_session_once…` and `RefreshTokenSecurityTests` |
| **Consolidated** | `SecurityPrimitivesTests.Generates_a_token_carrying_subject_email_and_roles` + `Includes_every_role_the_user_holds` → `Generates_a_token_carrying_subject_email_and_every_role_the_user_holds` | −1 | Same issuance path; one test asserts subject, email and both roles in order |
| **Consolidated** | `ContractRefinementTests.The_Manager_countersigns_only_after_the_customer…` and `…A_rejection_needs_a_reason…` folded into `ContractSignBeforeDepositTests.SIGN02` / `SIGN03` | −2 | They repeated SIGN02/SIGN03. Their unique assertions were moved, not dropped:<br>• review note: B 1001 refused; the decision event records actor, revision and note;<br>• reasons null, `""`, whitespace and B 1001 refused, with no state change;<br>• B a 1000-character reason accepted and kept whole;<br>• customer and technician notices carry the reason within 500 characters;<br>• the customer-facing `managerReview`;<br>• duplicate approval / rejection |
| **Consolidated** | `AutomaticQuotationTests.A_conditional_or_contradicting_conclusion_is_refused_and_the_criteria_decide` and `SurveyFeasibilityResultTests.All_criteria_suitable_is_FEASIBLE…` | −2 | Moved into `SurveyFeasibilityResultTests.A_failed_criterion…` (FEASIBLE override, FEASIBLE_WITH_CONDITIONS, B 2001-character reason, no save) and into `OnSiteSurveyTests.Assigned_technician_completes…` (FEASIBLE derived, customer view, no notice) |
| **Removed rows (same equivalence class)** | `PreSurveyCommandValidatorTests.Property_site_rules` rows latitude ±91 and longitude ±181; `Pre_survey_rules…` rows total −1 and usable −1 | −6 rows | The adjacent boundary rows (±90.0001, ±180.0001, 0) remain and prove the limit; the farther values add nothing |
| **Replaced Fact → Theory (B rows)** | `ContractRefinementTests.The_identity_number_is_exactly_12_digits…` | +6 rows | 12 digits with leading zeros (N/B), an old key with spaces normalised (N), 11 and 13 digits (B), non-numeric and whitespace (A), a replacement name (A). Each refusal asserts `VALIDATION_FAILED` + `details.supplement` and an unchanged supplement; the number never appears in audit details |
| **New Theory (gap)** | `ManufacturerWarrantyTests.Free_replacement_is_decided_only_by_the_agreed_period_fault_and_confirmed_facts` | +7 rows | `ReplacementEligibilityEngine` had **no** unit test. Rows:<br>• N: within the period, ELIGIBLE, end = start + 24 months;<br>• B: exactly at the end, EXPIRED;<br>• B: one minute before the warranty start, NOT_STARTED;<br>• A: null duration, NO_REPLACEMENT_ENTITLEMENT, no invented date;<br>• A: a covered but not replacement-eligible fault;<br>• A: unconfirmed facts, REQUIRES_REVIEW (a Manager must confirm);<br>• A: a legacy device without snapshot, LEGACY_REMEDY_SCOPE, no invented period |
| **Rewritten (outdated)** | `PerPanelServicePackageTests.TC21_TC22…` → `TC21_TC22_covered_panels_cannot_be_bought_again_and_installation_wide_disaster_is_no_longer_sold` | 0 | Covered panels refused with the actual code and `availableUnits: 0`; covered-panel selection refused; another customer's contract refused (`AFTER_SALES_PROJECT_NOT_FOUND`); installation-wide disaster refused twice (`SERVICE_PACKAGE_PRICING_UNIT_VALIDATION_FAILED`); no new subscription or checkout. The retired MAINTENANCE retail purchase was removed; per-panel retail mechanics are covered by `WarrantyExtensionPurchaseTests` |
| **Strengthened** | `SecurityPrimitivesTests.Token_validates_against_the_configured_issuer_audience_and_key` | 0 | It asserted only `NotNull(principal)`. It now asserts the issuer, audience, role and email claims |
| **Strengthened** | `FileServiceTests.Keys_outside_the_uploaders_own_prefix_are_rejected` (6 rows) | 0 | Asserts that no stored-file row exists after the refusal (no side effect) and reports the actual code on failure |
| **Renamed (stale name)** | `EquipmentLifecycleTests.Not_repaired_starts_the_replacement_at_once…` → `Not_repaired_waits_for_the_eligible_replacement_device_without_a_customer_step_or_a_charge_and_is_recorded_once` | 0 | Behaviour changed in `45e0452` (no automatic replacement); the name now states what is asserted |

Net change: −2 −1 −1 −2 −2 −6 +6 +7 = **−1** (1,681 → 1,680).

## 5. Priority business functions (hand-verified; result from `unit-final.trx`)

| Business function | Production source | Test (class.method) | N / A / B | Expected | Result |
|---|---|---|---|---|---|
| Login, one answer for every failure | `Identity/Login/LoginHandler.cs` | `LoginHandlerTests.Valid_credentials…`, `Every_failure_cause_gets_the_same_answer_and_no_session` | N, A | Tokens issued; same refusal, no session | Pass |
| 24 h absolute session | `Identity/RefreshTokens/RefreshTokenIssuer.cs`, `RefreshTokenHandler.cs`, `Infrastructure/Security/JwtAccessTokenService.cs` | `AbsoluteSessionLifetimeTests` (4) | N, B | End = login + 24 h; rotation keeps it; near the end the access token stops 30 s before; refused after; legacy tokens capped once | Pass |
| Rotation, replay, revocation | same | `RefreshAndLogoutHandlerTests` (4 methods, 6 results), `RefreshTokenSecurityTests` (5) | N, A | Spent once, replay revokes all, logout idempotent | Pass |
| Survey criteria and derived result | `OnSiteSurveys/OnSiteSurveyHandlers.cs` (`Validate`, `Merge`, `CompleteAsync`) | `SurveyFeasibilityResultTests` (2), `OnSiteSurveyTests.Assigned_technician_completes…`, `…Completed_surveys_are_locked…`, `…A_stale_revision…`, `…Only_the_confirmed_technician…` | N, A, B | Any NOT_SUITABLE → NOT_FEASIBLE; no override; reason non-blank, ≤ 2000 (2001 refused); unauthorized technician; stale revision; no-op amendment refused; one customer notification; no quotation | Pass |
| Identity number and account name | `CustomerContracts/ContractCustomerIdentity.cs`, `ContractTechnicalReviewHandlers.cs` | `ContractRefinementTests.The_identity_number_is_exactly_12_digits…` (7 rows), `…Finalization_requires_the_identity_number…` | N, A, B | 11 / 13 / non-numeric refused, leading zeros kept; name from the account; frozen at signature | Pass |
| Countersign and reject | `CustomerContracts/ContractSigningHandlers.cs` | `ContractSignBeforeDepositTests.SIGN01–SIGN10` | N, A, B | Customer first; unauthorized Manager, technician and Admin refused; duplicate refused; review note ≤ 1000; reason required (blank and 1001 refused, 1000 kept); payment refused for the rejected revision; new signatures after correction; snapshots kept | Pass |
| V4 clauses | `CustomerContracts/PaymentPlanCalculator.cs` | `PaymentPlanCalculatorTests.LEGAL_…`, `ContractRefinementTests.New_contracts_state_the_V4_payment_clauses…` | N, A | Legal basis, V4 timing and cash; no internal note; legacy drafts modernized (idempotent) | Pass |
| 30/70 split, rounding, total invariant | `PaymentPlanCalculator.cs` | `PaymentPlanCalculatorTests.FIN_*` (6 + 4 rows + 2) | N, A, B | Whole-VND deposit, deposit + balance = total, unsplittable totals refused | Pass |
| 72 h deadline (before / at / after) and late payment | `PaymentPlanCalculator.cs`, `PaymentPlanLedger.cs` | `PaymentPlanCalculatorTests.DUE_*` (2), `TechnicianCashConfirmationTests.CASH08_…` | N, B | Exactly at the deadline is on time; after it is overdue / late | Pass |
| Deposit / balance / start prerequisites | `InstallmentPaymentHandlers.cs`, `Installations/InstallationHandlers.cs` | `SimplifiedInstallationAndNoRefundTests.S03_S04_S10_S11…`, `S05_S08…`, `S07…`, `S02…` | N, A | Deposit after both signatures; balance after acceptance; start needs a signed contract, verified deposit and FEASIBLE survey; only the assigned technician | Pass |
| Technician cash | `InstallmentPaymentHandlers.cs`, `Payments/PaymentService.cs` | `TechnicianCashConfirmationTests.CASH01–CASH10` | N, A, B | Only the assigned technician; invalid amounts refused; a retry never settles twice; unique references | Pass |
| Ownership after full payment | `PaymentPlanLedger.cs` | `PaymentPlanWorkflowTests.BALANCE_paid_completes_the_contract_and_ownership_becomes_transfer_eligible` | N | Transfer-eligible only when both installments are paid | Pass |
| Free replacement (INDEPENDENT / legacy) | `Warranty/WarrantyEligibility.cs` (`ReplacementEligibilityEngine`) | `ManufacturerWarrantyTests.Free_replacement_is_decided_only…` (7 rows) | N, A, B | See §4 | Pass |
| Off-site repair, not repaired, return, replacement | `AfterSales/EquipmentPickupHandlers.cs`, `WarrantyDiagnosis.cs` | `OffSiteRepairTests` (all), `EquipmentLifecycleTests` (all) | N, A | Customer-booked return; eligible → awaiting device; chargeable → resolution required; invalid transitions refused | Pass |
| Warranty extension | `AfterSales/ServicePackageHandlers.cs`, `PanelCoverage.cs` | `WarrantyExtensionPurchaseTests` (5) | N, A, B | 6/12/24 months, per panel; one panel per order; alone only; inactive refused; term starts at the warranty end; no double cover; expired warranty refused | Pass |
| Disaster protection (per panel, full contract) | `ServicePackageHandlers.cs` | `PerPanelServicePackageTests.TC21_TC22…`, `TC23`, `TC20`, `TC26`, `TC27_C`, **`TC24`** | N, A | Covered panels refused; legacy installation-wide not sold; **partial selection refused (TC24)** | Pass, **except TC24 (Failed; §2)** |
| One-time paid maintenance | `AfterSales/ServiceCustomerHandlers.cs`, `ServiceQuotation*.cs` | `OneTimeMaintenanceTests` (11 tests: MAINT_001–006, 008/010, 009, 012–014; MAINT_011 belonged to the retired cash-receipt flow) | N, A, B | Inspection before payment; catalog prices; expiry; duplicate webhook; invalid transitions | Pass |

## 5a. Other modules (audited automatically and by sampling; no change was needed)

Catalog, Files, IoT, KnowledgeBase / RAG, Email, ExternalProviders, AdministrativeUnits, SystemSettings, Scheduling, SolarSimulation and Realtime were audited by:
- the classifier above;
- a duplicate-body scan (no identical test bodies found);
- a duplicate-name scan (the same names cover different handlers);
- a weak-assertion scan (35 candidates).

The weak-assertion candidates were reviewed. Most assert a boolean business predicate (for example "morning sun is in the east", "a free technician is eligible"), where `True` / `False` / `Null` is the exact expected value. The two genuinely weak ones were strengthened (§4).

## 6. Remaining gaps and observations

1. ~~TC24 / full-contract disaster protection~~: resolved by the owner decision and the production fix (§8).
2. **Misfiled journeys:**
   - `InstallationMaterialConsumptionTests.E2E_a_contract_with_cable…` and `InstallationAssetCorrectionTests.E2E_a_per_panel_package…` are end-to-end journeys inside Unit classes. They were not moved, because that would duplicate their class-private fixtures.
   - `QuotationOptionsTests` has one case that boots the web host (startup validation).
   - Reported here for reclassification later.
3. **In-memory component tests:** most `InstallationWorkflow` / `AfterSales` "unit" tests drive real handlers on an in-memory SQLite context (the project's convention). They are component-level, not isolated unit tests. PostgreSQL-specific behaviour (row locks, races) is covered only by `Integration/*Postgres*` tests, which are not in this scope.
4. **System clock:** `AbsoluteSessionLifetimeTests` uses the system clock (`RefreshTokenHandler` reads `DateTimeOffset.UtcNow`; injecting a clock would be a production change). Exactly-at-expiry is covered on the access token (end − 30 s) and with a token that expired 1 s ago, not with a frozen instant.
5. **Classification limits:** N/A/B per module (§3) is approximate, method-level and automated. §5 is the hand-verified traceability for the priority rules.

## 7. Addendum: warranty-extension renewal fix (after `deb4f30`)

**Production fix (approved scope):**
- `PurchaseAsync` refused any `warrantyExtensionPackageId` + `renewsSubscriptionId` request.
- Renewal eligibility and the checkout / settlement re-check required a **running manufacturer warranty**, which an extension in force never has.
- The eligibility view never listed extension terms as renewable.

Changed:
- `AfterSales/ServicePackageHandlers.cs`: guard, renewal eligibility, single-unit rule, checkout re-check, renewal link kept for extension.
- `AfterSales/PanelCoverage.cs`: `CanRenewWarrantyExtension`, `ConflictAsync`, `renewableSubscriptionIds`.

Disaster protection is unchanged.

| Unit run | Discovered | Passed | Failed | Skipped |
|---|---|---|---|---|
| After the renewal fix | **1,680** (baseline 1,681) | 1,679 | 1 (TC24, unchanged, §2) | 0 |

Per-test results: [`unit-test-results/unit-after-renewal-fix.csv`](unit-test-results/unit-after-renewal-fix.csv) (TRX `unit-renewal.trx`, local results directory).

`WarrantyExtensionPurchaseTests` was restructured with the same number of tests (5 → 5), so the count is unchanged:

| Test | N | A | B |
|---|---|---|---|
| `The_package_is_6_12_or_24_months_per_panel_and_is_bought_alone_never_with_the_contract_another_package_or_while_inactive` (merged two tests) | 6 / 12 / 24 accepted | 18 months, non per-panel, with contract, with disaster, inactive; no side effect | Month values |
| `One_panel_per_order_is_priced_at_the_unit_price_and_the_assigned_technician_orders_it_under_the_same_rules` | Customer one panel (price, allocation, unit, no link); assigned technician one panel | Default all panels, two panels, quantity ≠ units, foreign panel, technician two panels, **unrelated technician** (`AFTER_SALES_PROJECT_NOT_FOUND`) | **1 unit vs 2 units** |
| `Activation_starts_at_each_panels_own_warranty_end_and_an_expired_or_already_extended_panel_is_refused` (merged two tests) | Paid; start = warranty end; end = +12 months | Reserved while the checkout is open; already extended; expired manufacturer warranty | Each panel's own warranty end |
| `A_renewal_continues_the_same_panel_from_the_previous_end_just_before_it_expires_and_keeps_the_link` | Renewable id listed; renewal paid; start = previous end; end = +12 months; same panel, 1 unit; link kept | A new order for the expired-warranty panel refused | **One minute before** the previous end |
| `A_renewal_is_refused_for_another_panel_kind_or_term_twice_and_at_or_after_the_previous_end` | – | Another panel, 2 units, unknown term, disaster term, with contract, duplicate open renewal and after it was paid (`SERVICE_SUBSCRIPTION_OVERLAP`) | **Exactly at** and **after** the previous end (`AFTER_SALES_INVALID_STATE`) |

## 8. Addendum: full-contract disaster protection (after `96e3608`)

**Root cause of TC24:**
- `1cc8805` enforced "disaster protection covers every panel of the contract".
- `45e0452` (warranty replacement / package quantity) removed that block and allowed "fewer selected panels".
- The owner confirmed the full-contract rule on 2026-12-13.

**Production fix** (no API, DTO or schema change; no migration):

| File | Change |
|---|---|
| `AfterSales/ServicePackageHandlers.cs` | `PlanPanelPurchaseAsync` takes the eligible set from contract and asset data. It refuses:<br>• a partial, duplicate, foreign or ineligible selection;<br>• `quantity` ≠ N;<br>• no eligible panel;<br>• more eligible than contracted;<br>• a partly covered contract;<br>• a duplicate renewal.<br>A disaster renewal covers the complete current set from the renewed end. Checkout re-checks the full set under the contract lock |
| `AfterSales/PanelCoverage.cs` | `SellablePanelsAsync` (shared eligible set) and `CoversEveryEligiblePanel`. The eligibility view: no `selectionRequired` for disaster; blockers for reconciliation / partial coverage; renewals still offered for a partly covered contract |
| `AfterSales/AfterSalesPaymentSettlement.cs` | Settlement grants disaster cover only if the paid order still covers every eligible panel; otherwise the line becomes REVIEW_REQUIRED with unapplied money |

**Historical partial coverage (finding, no new policy invented):**
- A contract partly covered by an older disaster term (for example after a panel replacement) cannot be topped up with a partial order.
- It is covered as a whole when that term ends, or by renewing that term. The renewal covers the complete current eligible set from the term's end.
- Existing subscriptions, allocations and paid amounts are not changed.

**Execution evidence** (executable test counts; every Theory row is one test):

| Scope | Discovered | Passed | Failed | Skipped | Evidence |
|---|---|---|---|---|---|
| Unit `SmartSolar.Tests.Unit.*` | **1,680** (≤ 1,680 required) | **1,680** | **0** | **0** | [`unit-test-results/unit-disaster-fix.trx`](unit-test-results/unit-disaster-fix.trx), [`.csv`](unit-test-results/unit-disaster-fix.csv) |
| Integration + E2E (package, per-panel, warranty, after-sales cash, commercial; non-Postgres) | 32 | 32 | 0 | 0 | [`integration-test-results/integration-e2e-disaster-fix.trx`](integration-test-results/integration-e2e-disaster-fix.trx), [`.csv`](integration-test-results/integration-e2e-disaster-fix.csv) |
| PostgreSQL (per-panel packages, bundled cash, payment integrity, after-sales concurrency, after-sales migration) | 16 | 16 | 0 | 0 | [`integration-test-results/postgres-disaster-fix.trx`](integration-test-results/postgres-disaster-fix.trx), [`.csv`](integration-test-results/postgres-disaster-fix.csv) |

The TRX files have the console output stripped (results and error information kept).

Commands:
- **Unit:** `dotnet test tests/SmartSolar.Tests/SmartSolar.Tests.csproj -c Release --filter "FullyQualifiedName~SmartSolar.Tests.Unit."`
- **Integration / E2E:** `--filter "(FullyQualifiedName~Integration|FullyQualifiedName~EndToEnd)&(…Package|PerPanel|Warranty|AfterSalesCash|AfterSalesTechnicianCash|Disaster|Commercial)&FullyQualifiedName!~Postgres"`
- **PostgreSQL:** run with the local `SMARTSOLAR_TEST_POSTGRES` container and `--filter "FullyQualifiedName~PostgresPerPanelPackageTests|…PostgresBundledCashTests|…PostgresPaymentIntegrityTests|…PostgresAfterSalesConcurrencyTests|…PostgresAfterSalesMigrationTests"`

**N/A/B traceability for the changed rules** (hand-verified; result from `unit-disaster-fix.trx`, all Passed):

| Rule | Test | N | A | B |
|---|---|---|---|---|
| Full-contract disaster selection; claims only under the covering term | `PerPanelServicePackageTests.TC22_TC24_disaster_protection_covers_exactly_every_eligible_panel_and_a_claim_is_assessed_only_under_that_term` | One-eligible purchase (1 × unit price); claim under the term | 1 panel, duplicate row, foreign asset, unrelated technician (`AFTER_SALES_PROJECT_NOT_FOUND`), technician partial; no subscription or checkout created | N−1 panels; quantity N+1 and N−1; one eligible panel accepted |
| Technician full purchase; replacement; renewal; eligibility change | `PerPanelServicePackageTests.TC23_a_replacement_panel_never_inherits_old_coverage_is_never_topped_up_alone_and_the_renewal_covers_the_whole_contract` | Technician default order covers all N (units, price N × unit price, allocations, AWAITING_PAYMENT); renewal covers the current set (replacement in, original out) | Partial top-up of the replacement (`SERVICE_PANEL_SELECTION_VALIDATION_FAILED`); default order on a partly covered contract (`SERVICE_SUBSCRIPTION_OVERLAP`) | A panel added between checkout and payment → line REVIEW_REQUIRED, unapplied money, no cover |
| Covered contract / legacy / no eligible panel | `PerPanelServicePackageTests.TC21_TC22_covered_panels_cannot_be_bought_again_and_installation_wide_disaster_is_no_longer_sold` | – | Covered panels (`availableUnits: 0`), named covered panels, foreign contract, legacy installation-wide; no side effect | No eligible panel (`eligibleUnits: 0`) |
| Lot partial quantity | `PerPanelServicePackageTests.TC20_an_unserialised_lot_is_covered_by_unit_count_without_any_invented_serial` | Lot covered whole by unit count | 9 of 10 lot units refused | – |
| Renewal continuity and duplicate | `PerPanelServicePackageTests.A_renewal_of_per_panel_coverage_starts_when_the_current_term_ends_without_a_new_waiting_period` | Renewal from the term end, no new waiting period, link kept | Second renewal (`SERVICE_SUBSCRIPTION_OVERLAP`) | Start exactly at the previous end |
| Warranty extension unchanged (regression) | `WarrantyExtensionPurchaseTests` (5) | As in §7 | As in §7 | As in §7 |

Not covered by a dedicated Unit test: the disaster renewal attempted exactly at or after the term end. It uses the same `renewed.EndsAt <= now` check as warranty extension, which is tested at and after the end in `WarrantyExtensionPurchaseTests`.

**Count reconciliation (executable tests vs the §3 static estimate):**
- §3's method-level classifier counted 1,671 rows against 1,680 in TRX. The gap is `MemberData` rows, which a static scan cannot expand:
  - `Catalog/ProductImageHandlerTests.Reorder_requires_exactly_the_current_image_set` has 4 rows counted as 1 (+3): Catalog 156 → **159**.
  - `SolarSimulation/SimulationCalculatorTests` `Configurations` has 6 more rows (10 → 16): SolarSimulation 222 → **228**.
  - `RegionalBaselineTests.cs` also contains a second class (`RegionalAdvisorConsistencyTests`), counted under its own class name in TRX.
- TRX counts are the executable counts. The business scenarios in the traceability tables are documentation: one test can cover several scenarios (for example TC22_TC24), and a scenario can be spread over several tests.

**Remaining limitations:**
1. N/A/B counts per module (§3) are approximate and automated; §5, §7 and §8 are the hand-verified tables.
2. The full Integration / E2E / PostgreSQL suites were **not** rerun, only the related subsets above.
3. The local realtime-container test and the two V4 migration tests noted in the earlier cleanup reports are outside this scope.

## 9. Addendum: final contract, warranty data and scheduling refinement (after `1f6e019`)

**Result (`guides/unit-test-results/unit-final-refinement.trx` / `.csv`, one full Unit run after all changes):**
- **1,680 / 1,680 passed, 0 failed, 0 skipped.** The count is unchanged: no test was added or removed; existing tests were extended or renamed.

**Changed tests:**
- `CustomerBookingTests.The_deadline_is_capped_by_the_minimum_lead_and_slots_never_produce_a_due_deadline` (was `The_deadline_is_capped_by_the_minimum_lead_before_the_start`): production settings (acceptance lead 121, window 240, 08–12 / 13–17, 90-minute slots every 30 min, one custom-period technician), deterministic clock in Asia/Ho_Chi_Minh.
- `PaymentPlanCalculatorTests.LEGAL_generated_clauses_state_amounts_timing_and_legal_basis_without_internal_notes_or_new_obligations` (renamed from `…amounts_deadline…`): the balance wording; the operational 72 h is still `EffectiveBalanceDueHours`.
- `ContractRefinementTests` (V4 clauses assertion and the sample-PDF test): the INDEPENDENT policy is created and activated through the Admin/Manager handlers (no row edits); the snapshot, period text, due text and signatory title are checked.
- `PerPanelServicePackageTests.A_renewal_of_per_panel_coverage_starts_when_the_current_term_ends_without_a_new_waiting_period`: disaster renewal at and after expiration.
- `EarlyCompletionSchedulingTests` helper `ShortNoticeAsync` (used by `BookAsync` and the Postgres TC17): these scenarios book within the acceptance lead to probe released intervals and buffers. The Admin setting `acceptanceMinimumLeadMinutes` is set to 0 there, so each refusal still comes from the rule under test and not from the new lead check.

**N/A/B traceability (hand-verified, all Passed):**

| Rule | Test | N | A | B |
|---|---|---|---|---|
| Survey slots and booking never produce an acceptance deadline at or before creation | `CustomerBookingTests.The_deadline_is_capped_…` | Same day after the cut-off (10:30 at 07:59, deadline 08:29), custom evening period (17:30), next day (08:00): each with a deadline after `createdAt` and the right holder | 09:30 (future but inside the 121-min lead) refused `INVALID_BOOKING_TIME`, nothing stored | 10:00 = exactly now + 121 → not listed and refused; the list starts at 10:30 |
| Balance clause and due text | `PaymentPlanCalculatorTests.LEGAL_…`, `ContractRefinementTests.New_contracts_state_the_V4_payment_clauses_…` | New clauses: "thanh toán sau khi khách hàng nghiệm thu công trình." | No "giờ kể từ", "trễ hạn"; legacy drafts (72 h wording) corrected at finalization; idempotent | Operational 72 h kept (`EffectiveBalanceDueHours`) |
| Independent replacement from an Admin-created, Manager-activated version | `ContractRefinementTests.Sample_PDFs_render_…` | Snapshot: INDEPENDENT, 2 months, manufacturer 120 months kept; "02 tháng kể từ ngày nghiệm thu công trình" | COVERED-but-not-eligible fault stays not eligible; EXCLUDED fault never eligible | Installation workmanship line: no replacement; no-replacement and legacy PDFs rendered |
| Disaster renewal at expiration | `PerPanelServicePackageTests.A_renewal_…` | Paid exactly at `endsAt`: continuous, no waiting period | Renewal at `endsAt` and one day after → `AFTER_SALES_INVALID_STATE` | Paid one minute after `endsAt`: starts at payment, waiting period, no link, same allocations |

**Other verification:**
- **Integration / E2E (targeted, `integration-e2e-final-refinement.trx`):** 66 / 66 passed. Contract document / signing V4 / paper contract / per-panel package / rework schedule / pre-survey customer / survey requests / dispatch / scheduling / system settings endpoints, warranty, E2E.
- **PostgreSQL (targeted, local throwaway `pgvector/pgvector:pg17`):**
  - early completion, FE flow fixes, scheduling worker and scheduling/dispatch concurrency, signing V4, per-panel packages and system settings all passed after the TC17 helper change.
  - `PostgresContractSigningAndCashV4Tests.The_v4_migration_*` (2) fail **identically on the untouched `1f6e019`** (`CONTRACT_NOT_FINALIZED` / `CONTRACT_SIGNING_NOT_READY`). They are pre-existing, not caused by this change, and left as noted in §8.
- **Not covered by a Unit test:**
  - the visual PDF layout, inspected by rendering the 3 samples;
  - the TEST data script, which was syntax-checked, guard-checked and had its body transform checked on a sample policy, but was not run against any server.
