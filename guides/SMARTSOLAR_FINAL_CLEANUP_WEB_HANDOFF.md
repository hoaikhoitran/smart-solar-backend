# SmartSolar Web — final schema cleanup handoff (backend 2026-12-13)

Backend baseline `eaea35b` → final cleanup (migrations `20261212192454_OverdueNotificationTracking`, `20261212194100_FinalSchemaCleanup`).
Web checked: `HuuFuoc/smart-solar` main `b3e1902` (2026-12-12). Line numbers below are from that commit.

**Release rule:** the Web build that removes these calls must be live (or at least deployed together) when the new API goes live. Every route below now answers **404 `RESOURCE_NOT_FOUND`** (before: 410 `ENDPOINT_RETIRED` or 200). The removed response fields are simply absent from the JSON.

## 1. Removed routes that the Web still calls

| Route (all now 404) | Web usage at `b3e1902` | What to do |
|---|---|---|
| `GET /api/collections`, `GET /api/collections/{caseId}`, `POST …/{caseId}/activities`, `…/escalate`, `…/legal-review`, `…/resolve` | `src/services/api/endpoints.ts:586-593` (`collections.*`), `features/payment-plan/collectionRoutes.ts`, `features/sales-dashboard/SalesInsights.tsx`, `pages/manage/dashboard-page.tsx`, `routes/protectedRoutes.tsx`, `routes/paths.ts:70/146/173`, `config/portals.ts:90/131/183`, `useCollections.ts` | Remove the collection screens, routes, menu entries and hooks. Overdue follow-up happens outside the application. Show overdue state from the contract / installment instead (§2). |
| `GET /api/manager/payments/cash-receipts`, `GET …/cash-receipts/{receiptId}`, `GET …/cash-receipts/{receiptId}/evidence/url` | `endpoints.ts:419-421` (`managerPayments.cashReceipts*`), `services/cashReceiptService.ts`, `pages/cash-receipt-page.tsx`, `features/payments/cashReceiptRules.ts` | Remove the receipt history page and service. The payment desk (`GET /api/manager/payments`) shows the confirmed cash (`providerReference`, `confirmedByUserId`, `paidAt`, `amountPaid`). |
| `GET /api/technician/contracts/{id}/installments/{seq}/payment/cash-receipts/{receiptId}/evidence/url` | `endpoints.ts:554`, `features/cash-receipts/InstallmentCashReceipt.tsx` | Remove. |
| `GET /api/technicians/me/after-sales/quotations/{id}/payment/cash-receipts/{receiptId}/evidence/url` | `endpoints.ts:338`, `features/after-sales/ServiceCashReceipt.tsx`, `services/technicianAfterSalesService.ts` | Remove. |
| `POST /api/customers/me/after-sales/maintenance/{entitlementId}/book` | `endpoints.ts:151` (`bookMaintenance`), `services/customerAfterSalesService.ts`, `hooks/useCustomerServiceRequests.ts` | Remove the booking UI. Periodic maintenance is discontinued; one-time paid maintenance (`POST /api/customers/me/after-sales/one-time-maintenance`) is unchanged. |
| Legacy Sales quotation writes `PUT /api/quotations/{id}`, `POST/PUT/DELETE /api/quotations/{id}/lines[/{lineId}]`, `POST …/issue`, `…/revisions`, `…/confirm-survey-version`, `…/pricing-approval-request`, `PUT …/document`, `POST /api/survey-requests/{id}/quotations[/generate]`, `GET /api/quotations/pending-review`, `GET/POST /api/manager/quotations/pricing-approval[s]` | Only the **read** routes remain in `endpoints.ts:194-200` (`salesQuotations.bySurveyRequest`, `byId` = GET, still served). E2E scripts `tests/e2e/stack-3-contract.live.e2e.mjs`, `stack-flows.mjs:444-449`, `stack-8-invalid.live.e2e.mjs:351` still call the writes | Delete the write calls from the live E2E scripts (they already got 410). |
| `POST /api/technician/quotations/{id}/payment` (retired deposit route) | `endpoints.ts:269` builds `/technician/quotations/{id}/payment` — **GET is still served** (on-site payment state); only the POST is gone | Keep the GET; make sure nothing POSTs it (`tests/e2e/stack-3-contract.live.e2e.mjs:238`). |
| `POST /api/customers/me/contracts/{id}/signed-document`, customer `GET/POST /api/customers/me/quotations[...]`, `POST /api/installation-projects/{id}/acceptance` (staff), `PUT /api/installation-projects/{id}/checklist/{itemId}`, `PUT /api/admin/knowledge-documents/{id}/audience` | Only in live E2E scripts (`tests/e2e/customer-portal.live.e2e.mjs`, `stack-3-contract…`, `stack-8-invalid…`, `stack-flows.mjs:146`, `stack-2-knowledge.live.e2e.mjs:83`) | Remove from the scripts, or assert 404. |

Removed routes with no Web usage found: slot offers (customer / technician), Manager / staff readiness, technician safety check, survey conditions confirm, technician cash-receipt submissions, receipt accept / reject, refunds (`/api/sales/after-sales/refunds…`, `…/financial-review`), Manager technical review approve / return, chargeable replacement, customer equipment-substitution approve. The full list of the 58 removed operations is in `guides/SMARTSOLAR_FINAL_SCHEMA_CLEANUP_PLAN.md` §4.

## 2. Removed / changed response fields

| Response | Removed | Added / changed | Web files to update |
|---|---|---|---|
| Contract `paymentPlan` (`GET /api/contracts/{id}`, customer contract) | `legalReviewRequired`, `collection` (case list) | Each installment: `overdueNotifiedAt` (when the customer was told it is overdue; null = not yet) | `types/res/paymentPlanRes.ts`, `types/res/salesContractsRes.ts`, `features/payment-plan/InstallmentPlanPanel.tsx` |
| Installment payment view (`…/installments/{seq}/payment`) | `currentCashReceipt`, `cashReceipts` | – | `types/res/paymentPlanRes.ts`, `types/res/contractDirectoryRes.ts` |
| After-sales quotation payment (`…/quotations/{id}/payment`) | `currentCashReceipt`, `cashReceipts` | – | `types/res/technicianAfterSalesOnSiteRes.ts`, `types/res/technicianAfterSalesRes.ts` |
| Package cash order (`…/package-payments/{attemptId}`, customer `package-payments/{id}`) | `receiptStatus`, `currentCashReceipt`, `cashReceipts` | – | `types/res/customerAfterSalesRes.ts` |
| Admin finance overview (`GET /api/admin/finance/overview`) | `openCollectionCasesByStatus`, `negotiations`, `escalations` | `overdueInstallments` (count + amount of DUE installments past due), `overdueCustomersNotified` | `types/res/adminFinanceRes.ts`, `features/admin-dashboard/financeMapping.ts`, `FinanceOverview.tsx`, `AdminFinanceSection.tsx` |
| Admin after-sales overview (`GET /api/admin/after-sales/dashboard/overview`) | `openInstallationSlotOffers` | – | `types/res/adminAfterSalesRes.ts`, `features/admin-dashboard/AdminOverview.tsx` |
| After-sales dashboard metrics | metric `active_maintenance_subscriptions` | `completed_maintenance_visits` now means one-time maintenance (plus historical periodic visits) | `common/afterSales.ts` |
| Installation staff view (`GET /api/installation-projects/{id}`) | `checklist` | – | `types/res/managerInstallationsRes.ts`, `technicianInstallationsRes.ts`, `customerInstallationsRes.ts` |
| Subscription views (customer `subscriptions`, Manager `subscriptions[/{id}]`) | `remainingVisits`, `entitlements` | `visitMonths` stays (snapshot of historical MAINTENANCE terms) | `types/res/customerAfterSalesRes.ts`, `managerAfterSalesRes.ts`, `features/after-sales/SubscriptionList.tsx`, `StaffSubscriptionDialog.tsx`, `customerServiceRules.ts` |
| Service request view | `maintenanceEntitlementId` | – | `types/res/*AfterSalesRes.ts` |
| Sales task view | `entitlementId` | – | `types/res/salesAfterSalesRes.ts` |
| Cash confirmation errors | `PAYMENT_CASH_RECEIPT_UNDER_REVIEW` is never returned | Withdrawing a cash choice that changed meanwhile answers `PAYMENT_CASH_SELECTED` (409) | `features/payments/cashReceiptRules.ts` |

## 3. Removed request fields

| Request | Removed field | Effect if still sent |
|---|---|---|
| `POST /api/admin/after-sales/packages`, `PUT …/{id}` | `visitMonths` | Ignored. `kind` must be `DISASTER_PROTECTION` or `WARRANTY_EXTENSION` (400 for `MAINTENANCE`). `types/req/adminAfterSalesReq.ts` |
| `POST /api/customers/me/after-sales/purchases` | `maintenancePackageId` | Ignored. `types/req/customerAfterSalesReq.ts`, `features/after-sales/panelCoverageRules.ts` |
| Technician cart `PUT /api/technician/quotations/{id}/service-packages/{kind}` | `kind = MAINTENANCE` | 400 (only `DISASTER_PROTECTION`); `DELETE` of an old MAINTENANCE choice still works. |

## 4. Business rules the screens must reflect

- **Periodic maintenance is discontinued.** The customer catalog never lists `MAINTENANCE` packages; existing MAINTENANCE terms stay visible as history (no visits, no booking). Admin package forms offer only disaster protection and warranty extension.
- **Collections are gone.** Overdue = installment `DUE` and past `dueAt`; the customer is notified once (`overdueNotifiedAt`). The 72 h deadline, late payment (`paidLate`) and outstanding figures are unchanged.
- **Cash** is confirmed only by the assigned technician (mobile). No receipt queue, photo or review exists any more.
- **Refunds** do not exist; money received but not applied stays in `GET /api/manager/after-sales/unapplied-money`.
- **Installation start** needs a signed contract with verified deposit and a FEASIBLE survey; no checklist, readiness or safety confirmation exists.

## 5. API contract regeneration

Regenerate only the touched types from the new Swagger (443 operations, was 501); do not run a blanket `gen:api` over unrelated contracts.

## 6. Final behaviour changes (release checkpoint)

- **Warranty extension: one panel per order.** `POST /api/customers/me/after-sales/purchases` (and the technician order for the customer) with `warrantyExtensionPackageId` must send `targetAssets` with exactly one panel (`units: 1`). With several panels, or with the default "every eligible panel", the response is 400 `SERVICE_PANEL_SELECTION_VALIDATION_FAILED`, and `details` includes `requestedPanels`. Before, such an order was accepted and then failed at checkout or payment. Let the customer pick one panel and create one order per panel.
- **Warranty extension term:** it starts when the panel's manufacturer warranty ends (status PAID until then). A renewal continues the renewed term. It never starts before it was paid.
- **Survey amendment:** an amendment that changes nothing now returns 400 `VALIDATION_FAILED` ("The amendment changes nothing") instead of creating an empty version.
- No other request or response shape changed after this document was first written.

- **Warranty-extension renewal** (`renewsSubscriptionId`) is supported since the release after `deb4f30`: see [`SMARTSOLAR_CONTRACT_REFINEMENT_WEB_HANDOFF.md`](SMARTSOLAR_CONTRACT_REFINEMENT_WEB_HANDOFF.md) §9.
- **Disaster protection covers every eligible panel** (no selection, no partial quantity; owner decision 2026-12-13): see [`SMARTSOLAR_CONTRACT_REFINEMENT_WEB_HANDOFF.md`](SMARTSOLAR_CONTRACT_REFINEMENT_WEB_HANDOFF.md) §10.

## Final refinement (backend 2026-12-13, after `1f6e019`)

See `SMARTSOLAR_CONTRACT_REFINEMENT_WEB_HANDOFF.md` §11:
- contract balance wording without the 72-hour text (the operational deadline is unchanged);
- no "Thông tin bổ sung" or signing-method paragraph in the PDF;
- Vietnamese signatory title;
- warranty / free-replacement layout ("02 tháng kể từ ngày nghiệm thu công trình");
- TEST replacement-policy script;
- survey slots respecting the acceptance lead (400 `INVALID_BOOKING_TIME` for too-soon starts);
- disaster renewal at expiration.

No route, request or response shape changed.
