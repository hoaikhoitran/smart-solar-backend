# SmartSolar Mobile — contract, survey, approval and session refinement (backend 2026-12-13)

Backend baseline `a82c8bb`. No migration is needed. Mobile reference checked: `ee783f6`. Keep the existing UI; only the items below change.

## 1. Technician survey feasibility form

Routes are unchanged, under `api/technicians/me/appointments/{appointmentId}/onsite-survey` (role Technician, assigned technician only):
- `PUT` saves;
- `POST complete` completes;
- `POST amendments` amends.

- The three criteria `fireSafetySuitability`, `structuralSuitability` and `electricalSuitability` (`SUITABLE` / `NOT_SUITABLE`) are **all required** to complete.
- Do not send `installationFeasibility`; the backend derives it. Any NOT_SUITABLE criterion gives NOT_FEASIBLE. Sending a conclusion that contradicts the criteria, or `FEASIBLE_WITH_CONDITIONS`, returns 400 `VALIDATION_FAILED` (field `installationFeasibility`).
- **Mandatory explanation when any criterion is NOT_SUITABLE:** `feasibilityReasons` (≤ 2000 characters) is customer-facing. Empty or whitespace-only is refused at completion with 409 `ONSITE_SURVEY_INCOMPLETE` (existing code and status), `details.feasibilityReasons`. Show a required text box as soon as one criterion is NOT_SUITABLE.
- **Amendments:** an amendment that turns the result NOT_FEASIBLE also needs `feasibilityReasons`. An amendment that changes nothing returns 400 `VALIDATION_FAILED` ("The amendment changes nothing").
- A NOT_FEASIBLE survey cannot get a quotation cart (`QUOTATION_SURVEY_NOT_FEASIBLE`), a finalized contract (`CONTRACT_SURVEY_NOT_FEASIBLE`), a deposit or an installation.

## 2. Customer survey result

`GET /api/customers/me/survey-requests/{surveyRequestId}` has a **new** field `surveyResult`:
- `result` and `resultLabel` ("Không đủ điều kiện lắp đặt");
- `failedCriteria[]` with `{ criterion, label }`;
- `explanation`, the technician's reason (NOT_FEASIBLE only);
- `completedAt` and `version`.

It is null until the survey is completed. Notification type **`SURVEY_NOT_FEASIBLE`** arrives in-app and over SignalR: "Kết quả khảo sát cho thấy địa điểm chưa đủ điều kiện lắp đặt hệ thống điện mặt trời. Tiêu chí chưa đạt: … Lý do: …". Open the survey request detail from it.

## 3. Technician contract preparation: one identity field

`PUT /api/technician/contracts/{contractId}/technical-review/supplement` with body `{ expectedRevision, supplement }`:

- **The only manual identity field:** `supplement.identityNumber`, "Số định danh cá nhân/CCCD". Exactly 12 digits, sent as a **string** so leading zeros are kept; spaces are removed. Otherwise 400 `VALIDATION_FAILED` (`supplement`).
- **Never send a name:** `customerName`, `customerFullName`, `fullName` and `name` are refused. The customer's full name comes from the customer account; show it read-only from `customerSnapshot.customerName`.
- The supplement **replaces** the particulars object: always resend `identityNumber` together with any other particulars.
- **Finalize:** `POST /api/technician/contracts/{contractId}/technical-review/submit` `{ expectedRevision }`. Without a valid identity number (or with no name on the customer account) it returns **400 `CONTRACT_CUSTOMER_IDENTITY_VALIDATION_FAILED`**, with `details.identityNumber` / `details.customerName`. Finalization refreshes the name from the account. The name and number are frozen when the customer signs.
- Do not log the identity number or show it in notifications.

## 4. Manager rejection visible to the Technician and Customer

- **Technician:**
  - `GET /api/technician/contracts/{contractId}/technical-review` shows `review.status = "RETURNED"`, `review.reason` and `review.round`;
  - notification `CONTRACT_REJECTED_BY_MANAGER`: "… chưa được phê duyệt, cần chỉnh sửa. Lý do: …".
- **Correction:** supplement (resend `identityNumber`), then `submit` again. This is the existing revision workflow. The customer must sign again: the earlier signature was withdrawn and is never reused. Then the Manager countersigns.
- **Customer:**
  - notification `CONTRACT_RETURNED_FOR_CORRECTION`: "Hợp đồng … chưa được phê duyệt. Lý do: …";
  - `GET /api/customers/me/contracts/{contractId}` has a **new** field `managerReview { status, rejectionReason, decidedAt, round }`, with the reason present only while RETURNED.
- **Deposit:** no deposit can be started for a rejected revision (installment payment start is refused).

## 5. Contract preview and signing (Customer)

- `GET /api/customers/me/contracts/{contractId}/signing` returns the package; `POST …/signing/sign` signs (unchanged). A `reviewNote` is refused from the customer.
- The contract text now starts with **CĂN CỨ PHÁP LÝ**, followed by the V4 payment clauses (§7). Render `terms` as it is; uppercase lines are headings.
- The PDF (`…/signing/final-document/url`) prints the name and "Số định danh cá nhân/CCCD" in section 1, and warranty and free replacement as separate parts.

## 6. Warranty schedule: `src/components/contract/WarrantySchedule.tsx`

Findings in `ee783f6`:
- The "Chính sách" row prints `policyText()` (`policyKey v{policyVersion}`) and "Nguồn chính sách" prints `sourceReference`. Both are **internal**: remove them from the customer view.
- `faultsText()` prints fault codes ("E01 …"). Show names only in customer views.
- The component shows **no free-replacement terms at all.** Add a "Chính sách đổi mới miễn phí" block for `category === 'MANUFACTURER'`:
  - `replacementTermsModel === 'INDEPENDENT'` with `replacementDurationMonths` → "**{n} tháng**, tính từ thời điểm bắt đầu bảo hành", plus `replacementEligibleFaults` (names), `replacementConditions` and `replacementExclusions`;
  - `INDEPENDENT` with null duration → "Không áp dụng";
  - `LEGACY_REMEDY_SCOPE` → no period. Replacement only through the remedy scope "Thay thế". Never invent a period.
- Group the existing rows under "Chính sách bảo hành":
  - Thiết bị được bảo hành;
  - Đơn vị bảo hành;
  - Thời hạn;
  - Thời điểm bắt đầu;
  - Phạm vi (lỗi được bảo hành + phương thức khắc phục);
  - Điều kiện;
  - Trường hợp không được bảo hành (lỗi loại trừ + exclusions);
  - Hồ sơ cần có.

The fields are already in `ContractWarrantyItemView` (`replacementDurationMonths`, `replacementConditions`, `replacementExclusions`, `replacementEligibleFaults`, `replacementTermsModel`); add them to the type if they are missing.

## 7. Payment wording (Technician and Customer)

- Deposit: after the customer signs and the authorized Manager countersigns.
- Cash: PayOS QR, or cash confirmed on SmartSolar by the assigned technician.
- Installation: starts after the deposit is confirmed and the survey is FEASIBLE.
- Balance (70 %): due within 72 h after acceptance; a later payment is recorded as late.

Remove any copy about paper contracts before payment, cash receipts reviewed by Sales or Manager, or technicians not allowed to confirm cash.

## 8. Authentication: absolute 24-hour session

- **Login:** `POST /api/auth/login` returns `refreshTokenExpiresAt`, the absolute session end (login + 24 h, every role).
- **Refresh:** `POST /api/auth/refresh` rotates the refresh token but keeps the same `refreshTokenExpiresAt`. After the session end it returns 401 `AUTH_REFRESH_TOKEN_INVALID`: clear the secure storage and open the login screen.
- **Background refresh:** do not attempt a refresh after `refreshTokenExpiresAt`. Access tokens never outlive the session.
- **Existing sessions:** after the deploy, an existing session ends at most 24 h after its first refresh.

## 9. Warranty extension: single panel and renewal (backend 2026-12-13, after `deb4f30`)

**Customer:** same endpoint and rules as Web (`POST /api/customers/me/after-sales/purchases`, eligibility from `…/contracts/{contractId}/panel-coverage`).
- A renewal sends `renewsSubscriptionId`.
- Never drop `renewsSubscriptionId` to retry as a new purchase.

**Technician on behalf** (role Technician; only a technician of that installation, otherwise 404 `AFTER_SALES_PROJECT_NOT_FOUND`):
- **Eligibility:** `GET /api/technicians/me/after-sales/projects/{projectId}/panel-coverage`.
- **Order:** `POST /api/technicians/me/after-sales/projects/{projectId}/package-orders` (cash collected for it is confirmed under `…/package-payments/{attemptId}/cash/confirm`, unchanged):

```json
{ "warrantyExtensionPackageId": "…", "targetAssets": [ { "assetId": "<one eligible panel>", "units": 1 } ], "paymentMethod": "CASH" }
```

  Renewal body: `{ "warrantyExtensionPackageId": "…", "renewsSubscriptionId": "<extension term>", "paymentMethod": "ONLINE" }`.

- **Single panel:** the technician **selects exactly one eligible panel** for warranty extension.
  - It never covers "all eligible panels".
  - Several panels, `units ≠ 1` or the default selection → 400 `SERVICE_PANEL_SELECTION_VALIDATION_FAILED`.
  - Multiple panels need separate orders.
- **Disaster protection:** unchanged (the contract's panels as today).
- **Off-site acknowledgement:** the customer acknowledgement rules are unchanged; when the response is 409 with a disclosure, the customer acknowledges first.
- **Dates and errors:** as in the Web handoff §9.
  - New term: starts at the panel's manufacturer-warranty end.
  - Renewal: starts exactly at the renewed term's end; refused exactly at or after that end (`AFTER_SALES_INVALID_STATE`) and when already renewed (`SERVICE_SUBSCRIPTION_OVERLAP`).
