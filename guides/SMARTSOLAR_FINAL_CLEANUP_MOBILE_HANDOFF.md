# SmartSolar Mobile — final schema cleanup handoff (backend 2026-12-13)

Backend baseline `eaea35b` → final cleanup (migrations `20261212192454_OverdueNotificationTracking`, `20261212194100_FinalSchemaCleanup`).
Mobile checked: `iNguyenQuocDoan/Smart-Solar-Mobile` main `ee783f6` (2026-12-12). Paths below are from that commit.

**Release rule:** ship the Mobile update before (or together with) the new API. Removed routes answer **404 `RESOURCE_NOT_FOUND`**; removed response fields are simply absent.

## 1. Removed routes

No removed route is called by the Mobile source at `ee783f6` (the earlier `POST /api/installation-projects/{id}/acceptance` call was replaced by the customer route `POST /api/customers/me/installation-projects/{id}/acceptance`, which stays). The complete list of the 58 removed operations is in `guides/SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md` §4; relevant to technicians: cash-receipt submission and receipt-photo URLs, installation safety check, survey conditions confirm, installation slot offers.

## 2. Removed / changed response fields used by Mobile

| Response | Removed | Mobile code to update |
|---|---|---|
| Installment payment view (`GET /api/technician/contracts/{id}/installments/{seq}/payment`, customer equivalent) | `currentCashReceipt`, `cashReceipts` | `src/screens/TechDepositScreen.tsx:42-48, 261, 423-426` (`receiptStatusLabel`, `cashReceiptUnderReview`, receipt list), `src/components/payment/CustomerInstallment.tsx:21, 162`, `src/lib/payment/rules.ts` (`cashReceiptUnderReview`, `legacyOpenReceipt`) |
| After-sales quotation payment (`GET /api/technicians/me/after-sales/quotations/{id}/payment`) | `currentCashReceipt`, `cashReceipts` | `src/components/visit/RepairQuotation.tsx:19, 122`, `src/components/payment/CollectPayment.tsx:6-8, 89, 118, 130` (`legacyReceipt`, `openEvidence(cashReceiptId)`), `src/components/payment/CashConfirmSheet.tsx:8, 26` |
| Package cash order (`GET …/package-payments/{attemptId}`) | `receiptStatus`, `currentCashReceipt`, `cashReceipts` | `src/components/payment/PackageCashPanel.tsx:24-25` |
| Subscription views | `remainingVisits`, `entitlements` (`visitMonths` stays as history) | `src/lib/packages/display.ts:181-182`, `src/lib/api/types.ts:1659` |
| Installation technician view | `checklist` | `src/screens/TechInstallationScreen.tsx`, `src/lib/techInstallation.ts` |
| Contract `paymentPlan` | `legalReviewRequired`, `collection`; installments gain `overdueNotifiedAt` | `src/lib/api/types.ts` |
| Error codes | `PAYMENT_CASH_RECEIPT_UNDER_REVIEW` is never returned; a cash choice that changed meanwhile answers `PAYMENT_CASH_SELECTED` (409); `PAYMENT_CASH_RECEIPT_CONTEXT_MISMATCH` and `PAYMENT_CASH_RECEIPT_DUPLICATE` keep their names | `src/lib/payment/display.ts` (`paymentErrorMessage`) |

The cash confirmation itself is unchanged: `POST …/installments/{seq}/payment/cash/confirm`, `POST /api/technicians/me/after-sales/quotations/{id}/payment/cash/confirm`, `POST …/package-payments/{attemptId}/cash/confirm` (body `paymentAttemptId`, `amount`, optional `paymentReference`, `note`).

## 3. Periodic maintenance

| Mobile code | Change |
|---|---|
| `src/lib/quotation/rules.ts:183` `BUNDLED_KINDS = ['MAINTENANCE', 'DISASTER_PROTECTION']` | The technician cart accepts only `DISASTER_PROTECTION` (400 for `MAINTENANCE`). Keep `MAINTENANCE` only to display / remove an old DRAFT choice. |
| `src/lib/packages/rules.ts:18, 129` (`maintenancePackageId`) | The field is ignored by the purchase / order routes; remove it. |
| `src/lib/notifications.ts:24` `MAINTENANCE_DUE` | No longer sent (visit notices removed). `PACKAGE_EXPIRING` stays. |
| `src/lib/afterSalesVisit.ts:22-29`, `src/lib/serviceRequest.ts:17-48`, `src/lib/quotation/display.ts:76-102`, `src/components/quotation/QuotationContent.tsx:209` | Keep the labels: historical MAINTENANCE requests, visits and contract package snapshots stay readable. `ONE_TIME_MAINTENANCE` (paid, single) is unchanged. |

## 4. Business rules

- Cash: only the assigned technician confirms; there is no receipt photo, number queue or Sales / Admin review.
- Overdue balance: the customer is notified once; no collection follow-up in the app.
- Installation start: signed contract + verified deposit + FEASIBLE survey (no checklist / safety confirmation).
- Periodic maintenance: not sold, not bookable; historical terms read-only.


## 5. Final behaviour changes (release checkpoint)

- **Warranty extension (technician order and customer cart): one panel per order.** Send `targetAssets` with exactly one panel. Several panels, or the default "every eligible panel", return 400 `SERVICE_PANEL_SELECTION_VALIDATION_FAILED`, with `details.requestedPanels`. The term starts when that panel's manufacturer warranty ends.
- **Survey amendment** (technician): an amendment that changes nothing returns 400 `VALIDATION_FAILED` instead of creating an empty version.
- No other route or field used by Mobile changed after this document was first written.

- **Warranty-extension renewal** (`renewsSubscriptionId`) is supported since the release after `deb4f30`: see [`SMARTSOLAR_CONTRACT_REFINEMENT_MOBILE_HANDOFF.md`](SMARTSOLAR_CONTRACT_REFINEMENT_MOBILE_HANDOFF.md) §9.
- **Disaster protection covers every eligible panel** (no selection, no partial quantity; owner decision 2026-12-13): see [`SMARTSOLAR_CONTRACT_REFINEMENT_MOBILE_HANDOFF.md`](SMARTSOLAR_CONTRACT_REFINEMENT_MOBILE_HANDOFF.md) §10.

## Final refinement (backend 2026-12-13, after `1f6e019`)

See `SMARTSOLAR_CONTRACT_REFINEMENT_MOBILE_HANDOFF.md` §11:
- contract balance wording without the 72-hour text (the operational deadline is unchanged);
- no "Thông tin bổ sung" or signing-method paragraph in the PDF;
- Vietnamese signatory title;
- warranty / free-replacement layout ("02 tháng kể từ ngày nghiệm thu công trình");
- TEST replacement-policy script;
- survey slots respecting the acceptance lead (400 `INVALID_BOOKING_TIME` for too-soon starts);
- disaster renewal at expiration.

No route, request or response shape changed.
