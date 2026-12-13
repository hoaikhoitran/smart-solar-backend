# SmartSolar — final cleanup: class and sequence diagram delta

Baseline: **`eaea35b`**, the Lucidchart baseline. This page lists only what changed, so apply it as an incremental edit; don't redraw the diagrams.
Paths are relative to `src/`. **Removed** means the functionality no longer exists. **Kept (history)** means the stored data or values remain readable but nothing new is created.

## 1. Class specification

### 1.1 Removed entities and their relationships

| Entity (file) | Removed relationships | Replacement |
|---|---|---|
| `ContractCollectionCase`, `ContractCollectionActivity`, `CollectionCaseStatuses`, `CollectionActivityKinds` (`Modules/CustomerContracts/PaymentPlanEntities.cs`) | `ContractInstallment` 1–0..1 case, case 1–* activity, case → `FileReference` (evidence) | `ContractInstallment.OverdueNotifiedAt` (§1.2); history in `ContractEvent` `COLLECTION_CASE_ARCHIVED` |
| `CashReceiptSubmission`, `CashReceiptKinds`, `CashReceiptStatuses`, `CashReceiptErrorCodes`, `CashReceiptContext(s)`, `CashReceiptInput/View/Row`, `StaffCashReceiptView/Detail` (`Modules/Payments/CashReceiptEntities.cs`, file deleted) | `PaymentAttempt` 1–* receipt, receipt → installment / service quotation / user / file | Direct technician confirmation (unchanged): `CashPaymentContext` + `CashPaymentKinds` (`Modules/Payments/CashPaymentContext.cs`); history in `PaymentEvent` `CASH_RECEIPT_ARCHIVED` |
| `RefundRecord`, `RefundStatuses` (`Modules/AfterSales/AfterSalesEntities.cs`) | → `PaymentAttempt`, subscription, quotation, request, item, user, file | `UnappliedPayment` (unchanged, keeps `LegacyRefundRecordId`); history in `AfterSalesEvent` `REFUND_RECORD_ARCHIVED` |
| `MaintenanceEntitlement`, `EntitlementStatuses` (`Modules/AfterSales/AfterSalesEntities.cs`) | `ServiceSubscription` 1–* entitlement, entitlement 0..1–1 `ServiceRequest`, entitlement 1–* `SalesTask` | None: periodic maintenance is no longer sold. History in `AfterSalesEvent` `MAINTENANCE_VISIT_ARCHIVED` |
| `InstallationSlotOffer`, `InstallationSlotOfferStatuses` (`Modules/Installations/InstallationScheduleEntities.cs`) | → contract, project, technician | Scheduling proposals (unchanged) |
| `InstallationChecklistItem`, `ChecklistStatuses`, `ReadinessStatuses`, `SiteSafetyCheckStatuses` (`Modules/Installations/InstallationEntities.cs`) | `InstallationProject` 1–* checklist item, item → file | None. History in `InstallationEvent` `CHECKLIST_ITEM_ARCHIVED` |
| `Permission`, `RolePermission` (`Modules/Identity/Entities/`, files deleted) | `Role` *–* `Permission` | Role-based JWT authorization (unchanged: `Role`, `UserRole`) |

The EF configurations of these entities were removed with them: `ContractCollectionCaseConfiguration`, `ContractCollectionActivityConfiguration`, `CashReceiptSubmissionConfiguration`, `RefundRecordConfiguration`, `MaintenanceEntitlementConfiguration`, `InstallationSlotOfferConfiguration`, `InstallationChecklistItemConfiguration`, `PermissionConfiguration` and `RolePermissionConfiguration` (under `Infrastructure/Persistence/Configurations/**`). The matching DbSets were removed from `Infrastructure/Persistence/AppDbContext.cs`.

### 1.2 Modified entities

| Entity | Removed properties | Added |
|---|---|---|
| `ContractInstallment` (`Modules/CustomerContracts/PaymentPlanEntities.cs`) | — | `OverdueNotifiedAt : DateTimeOffset?` (the one overdue notice, claimed atomically) |
| `InstallationProject` (`Modules/Installations/InstallationEntities.cs`) | `ReadinessStatus`, `ReadinessDecidedAt`, `ReadinessDecidedByUserId`, `ReadinessReason`, `ReadinessRound`, `SafetyCheckStatus`, `SafetyCheckNote`, `SafetyCheckedAt`, `SafetyCheckedByUserId`, `SafetyCheckAssignmentId`; navigation `Checklist` | — |
| `OnSiteSurveyReport` (`Modules/OnSiteSurveys/OnSiteSurveyEntities.cs`) | `ConditionsConfirmedAt`, `ConditionsConfirmedByUserId`, `ConditionsConfirmedVersion`, `ConditionsConfirmationNote`, `RequiredPermits` | — |
| `ServiceRequest` (`Modules/AfterSales/AfterSalesEntities.cs`) | `MaintenanceEntitlementId` | — |
| `SalesTask` (`Modules/AfterSales/AfterSalesEntities.cs`) | `EntitlementId` | — |
| `ServicePackageKinds` | — | `Sellable = [DISASTER_PROTECTION, WARRANTY_EXTENSION]`. MAINTENANCE stays a valid stored kind (history) but is not sold |

### 1.3 Removed and replaced methods (application layer)

| Class (file) | Removed | Replacement |
|---|---|---|
| `CollectionHandlers` (`Modules/CustomerContracts/CollectionHandlers.cs`, deleted) | `PageAsync`, `GetAsync`, `RecordActivityAsync`, `EscalateAsync`, `RequestLegalReviewAsync`, `ResolveAsync` | None |
| `IContractUnitOfWork` / `ContractUnitOfWork.PaymentPlan.cs` | `AddCollectionCase`, `AddCollectionActivity`, `FindCollectionCaseAsync`, `FindOpenCollectionCaseAsync`, `GetCollectionCasesAsync`, `GetCollectionActivitiesAsync`, `ListOverdueInstallmentsWithoutCaseAsync` | `ListOverdueInstallmentsNotNotifiedAsync(now, limit)`, `TryClaimOverdueNoticeAsync(installmentId, now)` |
| `PaymentPlanLedger.SweepOverdueAsync` (`Modules/CustomerContracts/PaymentPlanLedger.cs`) | Opened a collection case | Claims `OverdueNotifiedAt` (conditional UPDATE), then sends `CONTRACT_BALANCE_OVERDUE` and records `INSTALLMENT_OVERDUE` (§2.1) |
| `PaymentService` (`Modules/Payments/PaymentService.cs`) | `FindCashReceiptAsync`, `GetCashReceiptForStaffAsync`, `HasCashReceiptUnderReviewAsync`, `IsCashReportedCollectedAsync`, `ListCashReceiptsAsync`, `ListCashReceiptsForQuotationAsync`, `PageCashReceiptsAsync`, receipt submission / review | Technician `ConfirmCash…` paths (unchanged) |
| `IPaymentUnitOfWork` / `PaymentUnitOfWork.cs` | `AddCashReceipt`, `FindCashReceiptAsync`, `GetCashReceiptRowAsync`, `HasOpenCashReceiptAsync`, `IsCashEvidenceUsedAsync`, `IsCashReceiptNumberUsedAsync`, `IsCashReportedCollectedAsync`, `ListCashReceiptsAsync`, `ListCashReceiptsForQuotationAsync` | — |
| `InstallmentPaymentHandlers`, `ServiceQuotationOnSite`, `ServicePackageHandlers` | `FindCashReceiptForTechnicianAsync`, `FindPackageCashReceiptForTechnicianAsync` | — |
| `ContractDocumentHandlers`, `AfterSalesEvidenceUrlHandlers` | `CashReceiptEvidenceUrlAsync`, `CashReceiptAsync` | — |
| `ServiceCustomerHandlers` (`Modules/AfterSales/ServiceCustomerHandlers.cs`) | `BookMaintenanceAsync` | — (reschedule now applies only to ONE_TIME_MAINTENANCE) |
| `SalesTaskHandlers` | `MarkNotCompletedAsync` (maintenance follow-up) | — |
| `IAfterSalesUnitOfWork` / `AfterSalesUnitOfWork.cs` | `FindEntitlementAsync`, `ListEntitlementsAsync`, `ListEntitlementsByStatusAsync`, `HasCashReceiptUnderReviewAsync` | — |
| `AfterSalesSweepService` | Maintenance visit notices, follow-up and expiry jobs; quotation-expiry hold for receipts under review | Package expiry reminder (kept) |
| `InstallationScheduleHandlers` (`Modules/Installations/InstallationSlotOfferHandlers.cs`, deleted) | `ListOffersForTechnicianAsync`, offer creation / selection / withdrawal | `AvailabilityAsync` moved unchanged to `Modules/Installations/InstallationAvailabilityHandlers.cs` |
| `IInstallationUnitOfWork` / `InstallationUnitOfWork.cs` | `FindSlotOfferAsync`, `ListSlotOffersAsync`, `GetChecklistAsync` | — |
| `OperationResultControllerBase` | `Retired*` helpers, `EndpointRetiredCode` | — |

Views and DTOs removed: `CollectionCaseView`, `CollectionCaseSummaryView`, `CollectionActivityView/Input`, `CollectionCaseFilter`, `EntitlementView`, `ChecklistItemView`, `InstallationSlotOfferView`, the cash-receipt views, and `InstallmentView.Collection` / `LegalReviewRequired`. `InstallationStaffView.Checklist` and the subscription view's `Entitlements` / `RemainingVisits` were also removed. `InstallmentView.OverdueNotifiedAt` was added. In `FinanceOverview`, the collection buckets were replaced by `OverdueInstallments` and `OverdueCustomersNotified`.

### 1.4 Modified methods (behaviour changed, signature kept)

| Method (file) | Change |
|---|---|
| `OnSiteSurveyHandlers.Merge` (`Modules/OnSiteSurveys/OnSiteSurveyHandlers.cs`) | Fix: the amended conclusion is derived from the merged criteria, the same value `ApplyData` stores. An amendment that changes nothing is refused again instead of creating an empty survey version |
| `SubscriptionTerms.StartTermIfPossibleAsync` (`Modules/AfterSales/ServicePackageHandlers.cs`) | Warranty extension:<br>• a renewal now continues the renewed term (before, it was overwritten with the original warranty end);<br>• the term never starts before it is paid and the installation handed over (before, it threw);<br>• it reads the order's single panel |
| `ServicePackageHandlers` panel plan (`PurchaseAsync` / `PurchaseForCustomerAsync`) | Warranty extension: one panel per order, refused at purchase with `SERVICE_PANEL_SELECTION_VALIDATION_FAILED`. Before, a multi-panel order was accepted and then failed at checkout or payment against `PanelCoverageRules.ConflictAsync` |

## 2. Sequence diagrams

### 2.1 Overdue detection: Flow 2, 30/70 balance (replaces the "collection case" sequence)

`InstallationScheduleWorker` → `PaymentPlanLedger.SweepOverdueAsync(limit)`:
1. `ListOverdueInstallmentsNotNotifiedAsync(now)` selects installments that are DUE, past `DueAt` (balance = 72 h after acceptance) and have `OverdueNotifiedAt IS NULL`.
2. For each one, in a transaction, `TryClaimOverdueNoticeAsync` runs `UPDATE … SET overdue_notified_at = now WHERE id = … AND overdue_notified_at IS NULL AND status = 'DUE' AND due_at < now`. If 0 rows are updated, skip it: another sweep or instance claimed it.
3. If the claim succeeds: notify the customer (`CONTRACT_BALANCE_OVERDUE`) and add the contract event `INSTALLMENT_OVERDUE`.
4. A later payment is accepted and flagged `paid_late` (unchanged). There is no case, escalation or resolution step.

**Remove from the diagram:** the Collections lifeline (`CollectionsController` / `CollectionHandlers`), and the activity, escalation, legal-review and resolution messages.

### 2.2 Cash payment: Flows 2 and 3

Remove the receipt sub-sequence: technician submits receipt → Sales/Admin review queue → accept/reject → payment. What remains, unchanged:
- Customer chooses CASH.
- The assigned technician calls `…/cash/confirm`, which runs `InstallmentPaymentHandlers.ConfirmCashAsync`, the service-quotation cash confirmation or the package cash confirmation.
- The payment attempt becomes PAID, with `confirmed_by_user_id` and a reference.

Legacy 100 % contracts are still confirmed by an Admin through `StaffPaymentDeskController`.

Nothing waits on a receipt any more: installment cancel, quotation replace/reject/cash cancel, and request cancel/duplicate/stop/not-fulfilled no longer check for one.

### 2.3 Flow 1: request → survey → quotation → contract

- Removed messages:
  - technician conditions confirmation (`POST …/onsite-survey/conditions/confirm`);
  - required permits;
  - customer quotation accept / reject / revision;
  - Sales manual quotation writes;
  - Manager pricing approval;
  - Manager contract technical review (approve / return);
  - customer signed-document upload;
  - technician quotation payment.
  The full list is in §3.
- Survey: the conclusion (FEASIBLE / NOT_FEASIBLE) is derived from the three criteria. FEASIBLE_WITH_CONDITIONS is history only and is refused on input.
- Contract signing: in-app signing by customer and company (unchanged). The legacy paper path remains (§4).

### 2.4 Flow 2: installation

- Removed:
  - the slot-offer lifeline (technician offers, customer selects);
  - Manager readiness approval;
  - technician site-safety check;
  - checklist updates;
  - internal acceptance;
  - customer equipment-substitution approval.
- Kept: scheduling proposals, assignment, start (signed contract + verified deposit + FEASIBLE survey), completion, customer acceptance, rework, and 30/70 installments with PayOS and direct cash.

### 2.5 Flow 3: after-sales

- Removed:
  - periodic-maintenance lifelines: package sale with maintenance, entitlement generation, `MAINTENANCE_DUE` notice, customer booking, Sales follow-up, visit expiry;
  - refund lifeline: financial review, refund list, settle.
- Kept:
  - one-time paid maintenance (pending owner confirmation);
  - paid repair;
  - warranty claims;
  - off-site pickup and return;
  - replacement;
  - per-panel disaster protection;
  - warranty extension (one panel per order).
- Off-site return and replacement (behaviour from baseline `45e0452`, unchanged by this cleanup):
  - a failed repair starts no replacement automatically;
  - free replacement is re-evaluated (`WarrantyDiagnosisService.FreeReplacementAsync`): `AWAITING_REPLACEMENT_DEVICE` when eligible, otherwise `RESOLUTION_REQUIRED` (chargeable replacement or unrepaired return);
  - the customer books the return (`EquipmentPickupHandlers.BookReturnAsync`) before the dispatcher schedules the return visit.

## 3. Removed API operations (58; 501 → 443)

These are exactly the 58 operations listed in [`SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md`](SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md) §4. Removed controller classes:
- `CollectionsController` (`Api/Controllers/PaymentPlanControllers.cs`)
- `AfterSalesRefundsController` (`Api/Controllers/WarrantyControllers.cs`)
- `CustomerQuotationsController`, `ManagerQuotationApprovalsController` (`Api/Controllers/QuotationControllers.cs`)

Removed controller actions, by file:
- `AfterSalesControllers.cs`: `Book`, `SubmitCashReceipt`, `CashReceiptEvidenceUrl`
- `PaymentControllers.cs`: `CashReceipts`, `CashReceipt`, `AcceptCashReceipt`, `RejectCashReceipt`, `CashReceiptEvidenceUrl`
- `PaymentPlanControllers.cs`: `SubmitCashReceipt`, `CashReceiptEvidenceUrl`, and the collection actions
- `InstallationControllers.cs`: `Checklist`, `SafetyCheck`, `AcceptInternally`, `ApproveSubstitution`
- `InstallationScheduleControllers.cs`: `Offer`, `Offers`, `Select`
- `OnSiteSurveyControllers.cs`: `ConfirmConditions`
- `ContractControllers.cs`: `SubmitSigned`
- `KnowledgeControllers.cs`: `SetAudience`
- `QuotationControllers.cs`: the 20 legacy quotation actions
- `WarrantyControllers.cs`: `Readiness`, `DecideReadiness`, `FinancialReview`, `ProposeReplacement`, `Approve`, `Return`, `List`, `Settle`

The `retired-endpoint` rate-limit policy (`Api/Extensions/PortalRateLimitingExtensions.cs`, `appsettings.json`) was removed.

## 4. Legacy functionality that remains supported

- **Paper signing** for contracts outside the in-app flow: `PaperSignatureHandlers` (`StartAsync`, `PutPageAsync`, `FinalizeAsync`, `ListAsync`) in `Modules/CustomerContracts/PaperSignatureHandlers.cs`. Exposed in `Api/Controllers/PaymentPlanControllers.cs`:
  - `TechnicianContractPaymentPlanController`: `POST signature-set`, `PUT signature-set/pages/{n}`, `POST signature-set/finalize`
  - `ContractDirectoryController` (support): the same three actions, plus `GET {contractId}/signature-sets` and `GET {contractId}/signed-pages/{fileId}/url`
  - `CustomerContractPaymentPlanController`: `GET signature-sets`, `GET signed-pages/{fileId}/url`
- **Official document:** `PUT/GET contracts/{id}/official-document(/url)` in `Api/Controllers/ContractControllers.cs`.
- **Legacy Admin cash** for 100 % contracts: `StaffPaymentDeskController`.
- **Historical values stay valid in the database:**
  - kind MAINTENANCE;
  - `REFUND_REQUIRED` / refund financial-resolution values;
  - `FEASIBLE_WITH_CONDITIONS`;
  - file purposes `COLLECTION_EVIDENCE` and `CASH_RECEIPT_URL`;
  - `unapplied_payment.legacy_refund_record_id`;
  - quotation and contract package snapshots, including `visit_months`.
- **Historical periodic-maintenance requests and Sales tasks** stay readable, and an open follow-up can still be closed.
