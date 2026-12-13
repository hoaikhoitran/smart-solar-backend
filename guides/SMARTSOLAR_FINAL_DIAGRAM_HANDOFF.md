# SmartSolar — Final diagram handoff (for the Lucidchart agent, backend 2026-12-14)

Source of truth: branch `release/final-coding`, HEAD `2beb9d4` + local uncommitted changes (not committed, not deployed). Read-only input for updating the ERD,
sequence and activity diagrams; nothing here was drawn. Paths are relative to the repository root; line numbers are those of this working tree.

## 1. Schema inventory (ERD)

- Before: 112 application tables. After `20261213184650_FinalBusinessAndSchemaConsolidation`: **110** (+ `__EFMigrationsHistory`). Full classification and reasons:
  `guides/SMARTSOLAR_FINAL_SCHEMA_AUDIT.md` § "Final table inventory".
- Remove from the ERD: `administrative_legacy_commune_map` (FK → `administrative_commune`), `administrative_catalog_import` (no FK).
- Keep, marked HISTORY_ONLY: `installation_equipment_substitution`, `installation_equipment_substitution_item`, `knowledge_document_audience_change`.
- Keep, marked legacy-contract use: `contract_signature_set`, `contract_signed_page`, `contract_signature_submission`.
- Unchanged and still active (draw as is): `disaster_claim`, `service_coverage_allocation`, `service_item_fact_confirmation`, `service_subscription`,
  `equipment_pickup_receipt`, `equipment_pickup_item`, `installed_asset`, `administrative_province`, `administrative_commune`, `operational_zone`,
  `operational_zone_commune`, `technician_zone_membership`.
- B2C (`20261213142632_RemoveCorporateCustomerFields`, already in the model): `customer` has no `customer_type`, `company_name`, `tax_code`.
- Model sources: `src/SmartSolar.Infrastructure/Persistence/Migrations/AppDbContextModelSnapshot.cs`, `src/SmartSolar.Infrastructure/Persistence/AppDbContext.cs`.

## 2. Migration delta

| Migration | Operations | Files |
|---|---|---|
| `20261213142632_RemoveCorporateCustomerFields` | DROP COLUMN `customer.company_name`, `customer_type`, `tax_code` | `src/SmartSolar.Infrastructure/Persistence/Migrations/20261213142632_RemoveCorporateCustomerFields.cs` |
| `20261213184650_FinalBusinessAndSchemaConsolidation` | DROP TABLE `administrative_catalog_import`, `administrative_legacy_commune_map` (Down re-creates them empty) | `src/SmartSolar.Infrastructure/Persistence/Migrations/20261213184650_FinalBusinessAndSchemaConsolidation.cs` |

SQL: `guides/sql/FINAL_BUSINESS_AND_SCHEMA_CONSOLIDATION_PREFLIGHT_READONLY.sql`, `…_DEPLOY_IDEMPOTENT.sql` (covers both migrations, each guarded; verified from
`FinalSchemaCleanup` and from an already-applied B2C state), `…_VERIFY.sql`. No disaster-workflow schema change (claim statuses unchanged).

## 3. Removed API routes (draw nowhere)

| Route | Since | Code note |
|---|---|---|
| `POST /api/manager/after-sales/requests/{requestId}/claim-decision` | 2026-12-14 | `src/SmartSolar.Api/Controllers/AfterSalesControllers.cs` (comment where the action was) |
| `GET /api/administrative-units/legacy-lookup` | 2026-12-14 | `src/SmartSolar.Api/Controllers/AdministrativeUnitsController.cs` |
| `POST /api/installation-projects/{projectId}/equipment-substitution/approve` | 2026-12-14 (earlier commit) | `src/SmartSolar.Api/Controllers/InstallationControllers.cs` |
| Customer-side `…/equipment-substitution/approve`, pricing-approval routes | before | already absent |

Kept: `POST /api/customers/me/after-sales/requests/{requestId}/reconsideration` (only for claims rejected before 2026-12-14; re-evaluated automatically).

## 4. Flow 3 (after-sales) — finalized methods

Actors: Customer, Technician, Manager (operations, factory result, physical replacement registration), Admin (dispatch), Backend (automatic decisions).
No Manager approval of warranty, free replacement or disaster claims.

1. **Report** — `ServiceCustomerHandlers.CreateFaultAsync` (`src/SmartSolar.Modules/AfterSales/ServiceCustomerHandlers.cs`); a disaster claim is recorded by
   `NewClaimAsync` (line 124): `SUBMITTED` or `NOT_ELIGIBLE` (term, type, waiting period, panel allocation).
2. **Inspection / diagnosis** — technician submits equipment, fault code, cause, method, photos: `TechnicianServiceHandlers.ReportInspectionAsync`;
   preview `WarrantyDiagnosisService.PreviewAsync` (`src/SmartSolar.Modules/AfterSales/WarrantyDiagnosis.cs:445`) and submission share
   `EvaluateAsync` (line 129).
3. **Automatic entitlement** — `AutomaticCoverage.RunAsync` (`src/SmartSolar.Modules/AfterSales/AutomaticEntitlement.cs:306`):
   - pending disaster claim first: `DisasterClaimEvaluation.ApplyAsync` (line 349) using `ResultAsync` (line 331) → `APPROVED` (no decider) /
     `NOT_ELIGIBLE` / stays `SUBMITTED` without visit evidence;
   - warranty engine `WarrantyEligibilityEngine.Evaluate` (`src/SmartSolar.Modules/Warranty/WarrantyEligibility.cs:156`), snapshot rules in
     `Snapshotted` (line 203), disaster candidate `Disaster` (line 313): no confirmation gates; only recorded negative facts apply;
   - coverage applied by `CoverageApplication.ApplyAsync` (line 14): free → AUTHORIZED; chargeable → quotation; data missing → INSUFFICIENT_INFORMATION.
4. **Optional facts** — technician `RecordTechnicianFactAsync` (line 700), Manager correction with evidence `ConfirmFactAsync` (line 685).
5. **Historical contracts only** — Manager `ServiceManagerHandlers.DecideCoverageAsync` (`src/SmartSolar.Modules/AfterSales/ServiceManagerHandlers.cs:286`;
   evaluates a pending claim first).
6. **Quotation / payment** (chargeable, disaster remainder) — `ServiceQuotationHandlers` / technician pricing; support reserved at issue, consumed at acceptance
   (`AfterSalesWorkflow.Reserve/Release/Consume`).
7. **Off-site repair** — `EquipmentPickupHandlers` (`src/SmartSolar.Modules/AfterSales/EquipmentPickupHandlers.cs`): pickup → customer acknowledgement →
   `RecordOutcomeAsync` (line 554; NOT_REPAIRED finalizes the free-replacement entitlement via `OffSiteEntitlement.ResolveFailedRepairAsync`,
   `AutomaticEntitlement.cs:410`, engine `ReplacementEligibilityEngine.Evaluate`, `WarrantyEligibility.cs:407`) →
   free: `ApproveReplacementAsync` (line 651; exact original product via `ReplacementEquipment.ValidateAsync`, `AutomaticEntitlement.cs:471`) /
   not entitled: `AuthorizeUnrepairedReturnAsync` (line 976) or Flow 2 `StartReplacementPurchaseAsync` (line 394) → return booking → `VerifyReturnAsync` (line 251).
8. **Work report and acceptance** — `TechnicianServiceHandlers.ReportWorkAsync`, `ServiceCustomerHandlers.DecideCompletionAsync`; at acceptance
   `TransferCoverageAsync` (`ServiceCustomerHandlers.cs:386`) moves coverage to an accepted replacement **within the same contract**.

## 5. Flow 4 (service packages) — finalized rules

- Eligible panels: `PanelCoverageRules.SellablePanels` / `SellablePanelsAsync` (`src/SmartSolar.Modules/AfterSales/PanelCoverage.cs:181`, `:189`) — ACTIVE,
  operational panels of the contract's installation; REPLACED originals, pending replacements and non-operational (returned unrepaired) panels excluded.
- Disaster protection: every eligible panel of the contract, no partial order; warranty extension: one serialised panel; renewals unchanged; checkout and
  settlement re-validate (`AfterSalesPaymentSettlement.cs`).
- **Contract-scoped coverage** (owner decision 2026-12-14): free replacement → coverage continues on the accepted replacement (same contract and term);
  Flow 2 purchase → new contract owns the new panel (may buy its own protection); the original's paid coverage stays on the original; no cross-contract
  transfer, refund or compensation.

## 6. Entity changes to draw

| Entity | Change |
|---|---|
| `DisasterClaim` (`src/SmartSolar.Modules/AfterSales/AfterSalesEntities.cs:722`) | Same columns. `APPROVED` / `NOT_ELIGIBLE` now set by the backend (`decided_by_user_id = NULL`); `REJECTED` / `RECONSIDERATION_REQUESTED` historical only. |
| `ServiceCoverageAllocation` (`AfterSalesEntities.cs:104`) | Same columns; `ended_at` + `transferred_to_allocation_id` used by the within-contract transfer. |
| `AdministrativeLegacyCommuneMap`, `AdministrativeCatalogImport` | Removed (classes, DbSets, configurations). |
| `Customer` | No corporate fields (B2C). |
| Statuses / outcomes | `EntitlementOutcomes.AwaitingClaimDecision` no longer produced; claim events `CLAIM_ELIGIBLE` / `CLAIM_NOT_ELIGIBLE` replace `CLAIM_APPROVED` / `CLAIM_REJECTED`. |

## 7. Administrative catalog

Importer `AdministrativeCatalogImporter.RunAsync` (`src/SmartSolar.Infrastructure/Persistence/AdministrativeUnits/AdministrativeCatalogImporter.cs:29`) and
`CatalogDiffPlanner.Compute` (`src/SmartSolar.Modules/AdministrativeUnits/Import/CatalogDiffPlanner.cs:27`): current catalog only, idempotent from the data diff
(no import-history table), older datasets refused; CLI `src/SmartSolar.Api/Cli/AdministrativeCatalogCli.cs`.
