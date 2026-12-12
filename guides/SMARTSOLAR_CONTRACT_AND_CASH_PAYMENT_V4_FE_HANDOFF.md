# SmartSolar — Contract Signing & Cash Payment V4 — FE Handoff (Web + Mobile)

- Backend: branch `feat/warranty-extension`, Business V4 on top of `a36a92c` (Business V3).
- Migration: `20261211155912_ContractSignBeforeDepositAndDirectCash`.
- Every route, field and code below was read from the implemented controllers and records (2026-12-12). If something you need is not here, ask the backend rather than guessing.
- **Follow-up change (same day):** the installation start without Manager readiness approval, the survey's legal-document assessment and the removal of
  refunds are described in `guides/SMARTSOLAR_INSTALLATION_START_AND_NO_REFUND_FE_HANDOFF.md`; it takes precedence where they differ.

Part A is shared by every client. Part B is **Mobile** (technician app and customer app); Part C is **Web** (customer portal, Manager, Sales, Admin).

---

# Part A — Shared reference

## A.1 Conventions

- **JSON.** camelCase. Enums and status codes are UPPER_SNAKE strings. Money is a whole-VND number. Times are ISO-8601 with offset.
- **Envelope.** Every response uses the same envelope:

  ```json
  { "isSuccess": true, "traceId": "00-…", "data": { }, "error": null }
  { "isSuccess": false, "traceId": "00-…", "data": null,
    "error": { "code": "CONTRACT_SIGNING_NOT_READY", "message": "…", "details": { "blockers": ["CONTRACT_NOT_FINALIZED"] }, "fieldErrors": null } }
  ```

- **HTTP status by error code.** The status follows the code, so always branch on `error.code`:

  | Code pattern | HTTP |
  |---|---|
  | `*_NOT_FOUND` | 404 |
  | `VALIDATION_FAILED` or any code containing `VALIDATION` | 400 |
  | `AUTH_FORBIDDEN` (role policy) / `FORBIDDEN` (business role check) / `FILE_UPLOAD_NOT_ALLOWED` | 403 |
  | missing or expired token | 401 `AUTH_UNAUTHORIZED` |
  | retired route | 410 `ENDPOINT_RETIRED` (`details.replacement`) |
  | any other business code (state, conflict, duplicate, stale revision) | 409 |
  | schema not migrated | 503 `SCHEMA_NOT_READY` |

- **Paging.** List endpoints return `{ items, page, pageSize, totalItems, totalPages }`.

## A.2 What changed

| Before (V3) | Now (V4) |
|---|---|
| Technician submits → Manager **approves** → deposit 30 % → customer signs → company countersigns | Technician **finalizes** → **customer signs** → **Manager countersigns** (or **rejects** with a reason) → **deposit 30 % opens** |
| Deposit before any signature | Deposit only after **both** signatures |
| CASH: technician uploads a receipt photo and number → Sales/Admin accepts or rejects it | CASH: the **assigned technician confirms** the money received in one call; it settles at once (no photo, no queue) |
| An Admin could hold a signatory authorization | **Only Managers** countersign, each with an Admin-issued authorization; Admins cannot sign |

Invariants:
- **Signed ≠ paid.** A `SIGNED` contract may still owe its deposit.
- **Deposit paid ≠ fully paid.** The 70 % balance opens at the customer's acceptance, with a 72-hour deadline. The late flag and collections work as before.
- **Installation requires both signatures and a paid deposit.** Read `paymentPlan.readyForInstallation`; don't recompute it.

## A.3 Statuses

### Contract lifecycle (30/70 contracts)

| Situation | `status` | `review.status` | signing `state` | `paymentPlan.stage` |
|---|---|---|---|---|
| Technician preparing the draft | `DRAFT` | `DRAFT` | `NOT_READY` | `DRAFT_CREATED` |
| Finalized, waiting for the customer | `DRAFT` | `PENDING_REVIEW` | `AWAITING_CUSTOMER_SIGNATURE` | `DRAFT_CREATED` |
| Customer signed, waiting for the Manager | `DRAFT` | `PENDING_REVIEW` | `AWAITING_COMPANY_SIGNATURE` | `DRAFT_CREATED` |
| Manager rejected (back to the technician) | `DRAFT` | `RETURNED` (+ `reason`) | `NOT_READY` | `DRAFT_CREATED` |
| Both signed, deposit unpaid | `SIGNED` | `APPROVED` | `SIGNED_IN_APP` | **`SIGNED_AWAITING_DEPOSIT`** (new) |
| Both signed, deposit paid | `SIGNED` | `APPROVED` | `SIGNED_IN_APP` | `READY_FOR_INSTALLATION` |
| Balance open, overdue, or paid | `SIGNED` / `PAID` | `APPROVED` | `SIGNED_IN_APP` | `BALANCE_DUE` / `BALANCE_OVERDUE` / `FULLY_PAID` |
| Legacy deposit-first contract still in flight | `AWAITING_SIGNATURE` | `null` | `AWAITING_…` or `SIGNED_ON_PAPER` | `DEPOSIT_VERIFIED` |

- `PENDING_REVIEW` now means "finalized, open for signatures", and `APPROVED` now means "countersigned".
- Legacy contracts have `review.status = null`.

### Installment `paymentState`

Values: `NOT_PAYABLE`, `AWAITING_PAYMENT`, `ONLINE_IN_PROGRESS`, `AWAITING_CASH_CONFIRMATION`, `PAID`. `AWAITING_CASH_CONFIRMATION` means the customer chose cash and the assigned technician has not confirmed it yet.

### Payment attempt `status`

Values: `PENDING`, `PROCESSING`, `PAID`, `CANCELLED`, `EXPIRED`, `FAILED`. `method` is `ONLINE` or `CASH`.

### Installment `status` / `installmentStatus`

Values: `PENDING` (not open yet; the balance before acceptance), `DUE` (payable), `PAID`, `CANCELLED`.

### Warranty schedule

- `warrantySchedule.state`:
  - `COMPLETE`;
  - `INCOMPLETE` — some line has no active policy; `missingPolicyLines` lists the `lineKey`s;
  - `NOT_RECORDED` — legacy contract without a schedule.
- Item `status`: `SNAPSHOTTED` or `POLICY_MISSING`.
- Item `category`: `MANUFACTURER`, `INSTALLATION_WORKMANSHIP` or `REPAIR_WORKMANSHIP`.
- Item `startRule`: `INSTALLATION_ACCEPTANCE`, `MANUFACTURER_ACTIVATION`, `HANDOVER` or `REPAIR_COMPLETION`.

### Cash receipts (read-only history)

- `currentCashReceipt` / `cashReceipts` can still appear on old payments. Their statuses are `SUBMITTED`, `ACCEPTED`, `REJECTED` and `WITHDRAWN`.
- No receipt is created, accepted or rejected any more.
- A receipt still `SUBMITTED` from before V4 is kept as it is. While it stays open:
  - the payment stays `AWAITING_CASH_CONFIRMATION`;
  - cancel or switch-to-online answers `409 PAYMENT_CASH_RECEIPT_UNDER_REVIEW` ("A cash receipt sent before Business V4 is still open…");
  - the assigned technician's normal **Confirm cash received** settles the payment once and sets the receipt to `WITHDRAWN`, with `reviewReason` filled.

## A.4 Shared response objects (exact fields)

### `SigningPackageView`

Returned by `GET …/signing`, `POST …/sign`, `POST …/company-sign`, `POST …/reject` and `POST …/withdraw`.

```json
{
  "contractId": "6d1c…", "contractNumber": "HD-2026-000123", "contractStatus": "DRAFT",
  "state": "AWAITING_CUSTOMER_SIGNATURE",
  "documentHash": "9f2b…64 hex…", "approvedRevision": 9,
  "statement": { "version": "CONTRACT-SIGNING-V3-2026-12-11", "text": "Tôi đã đọc, hiểu và đồng ý…" },
  "blockers": [],
  "signatures": [
    { "signatureId": "…", "party": "CUSTOMER", "signerRole": "CUSTOMER", "signerUserId": "…", "signatoryTitle": null,
      "method": "IN_APP_HANDWRITTEN", "documentHash": "9f2b…", "approvedRevision": 9, "signatureFileSha256": "…",
      "acceptanceStatementVersion": "CONTRACT-SIGNING-V3-2026-12-11", "signedAt": "2026-12-12T09:15:00+07:00",
      "signingSession": 1, "status": "VALID", "withdrawnAt": null, "withdrawalReason": null }
  ],
  "contract": { "…": "ContractTechnicalReviewView, see below" },
  "disclaimer": "…",
  "signingSession": 1,
  "pendingResetRequest": null,
  "finalDocument": null,
  "signingContent": { "…": "frozen content the hash covers" },
  "signingContentFrozen": true
}
```

- `party`: `CUSTOMER` or `COMPANY`.
- Signature `status`: `VALID` or `WITHDRAWN`. A withdrawn signature is kept as evidence and is never reused.
- `finalDocument`, once both have signed:

  ```json
  { "contractId": "…", "status": "PENDING|GENERATED|FAILED", "attempts": 1, "lastError": null, "requestedAt": "…", "lastAttemptAt": "…",
    "generatedAt": "…", "documentHash": "…", "approvedRevision": 9, "signingSession": 1, "packageSha256": "…",
    "pdfSha256": "…", "pdfSizeBytes": 183422, "rendererVersion": "…", "fileId": "…" }
  ```

- `pendingResetRequest` is `{ "requestId", "signingSession", "requestedAt", "reason" }` or `null`.
- `blockers` values:
  - `CONTRACT_NOT_FINALIZED`;
  - `SURVEY_NOT_FEASIBLE`;
  - `WARRANTY_POLICY_MISSING`;
  - `COMPANY_IDENTITY_NOT_CONFIGURED`;
  - `SIGNING_RESET_PENDING`;
  - `SIGNED_ON_PAPER`;
  - `PAPER_SIGNATURE_IN_PROGRESS`;
  - `LEGACY_CONTRACT_PAPER_FLOW_ONLY`;
  - `CONTRACT_{STATUS}`.

  `DEPOSIT_NOT_VERIFIED` and `MANAGER_TECHNICAL_APPROVAL_NOT_CURRENT` no longer exist.

### `ContractTechnicalReviewView`

Returned by `GET …/technical-review` and embedded as `contract` in the signing package.

```json
{
  "contractId": "…", "contractNumber": "HD-2026-000123", "version": 1, "status": "DRAFT", "paymentPlan": "DEPOSIT_30_BALANCE_70",
  "currency": "VND", "totalAmount": 57000000, "installationTotal": 50000000, "servicePackagesTotal": 7000000, "installationWarrantyMonths": 24,
  "customer": { }, "pricing": { }, "technicalSurvey": { },
  "paymentTerms": [ { "sequence": 1, "kind": "DEPOSIT", "amount": 17100000, "status": "PENDING", "dueAt": null },
                    { "sequence": 2, "kind": "BALANCE", "amount": 39900000, "status": "PENDING", "dueAt": null } ],
  "warrantySchedule": { "state": "COMPLETE", "items": [ "…see below…" ], "missingPolicyLines": [] },
  "terms": "…", "supplement": { "representativeName": "…" },
  "review": { "status": "PENDING_REVIEW", "round": 1, "submittedAt": "…", "reviewedAt": null, "reason": null, "approvalCurrent": true },
  "allowedActions": { "canSupplement": false, "canSubmit": false, "canApprove": false, "canReturn": false, "canReject": true, "canCountersign": true },
  "revision": 12,
  "references": { }, "estimatedProduction": { }, "approvedConfiguration": { }
}
```

- `canApprove` and `canReturn` are always `false` in V4. Drive the buttons from `canSubmit` (Finalize), `canReject` and `canCountersign`.
- The `allowedActions` depend on who reads the view (technician or Manager).

### Warranty schedule item

The same item appears in `GET /api/contracts/{id}/warranty-schedule` (staff) and `GET /api/customers/me/contracts/{id}/warranty-schedule`.

```json
{ "warrantyItemId": "…", "lineKey": "Q1-L2", "lineNumber": 2, "productId": "…", "sku": "PNL-550", "name": "Tấm pin 550W", "manufacturer": "JINKO",
  "model": "Tiger Neo 550", "productType": "SOLAR_PANEL", "quantity": 10, "category": "MANUFACTURER", "status": "SNAPSHOTTED",
  "policyId": "…", "policyKey": "MANUFACTURER:…", "policyVersion": 3, "provider": "MANUFACTURER", "providerName": "Jinko Solar",
  "durationMonths": 144, "startRule": "INSTALLATION_ACCEPTANCE", "conditions": "…", "exclusions": "…", "requiredEvidence": "…",
  "remedyScope": ["REPAIR", "REPLACE"], "sourceReference": "…",
  "coveredFaults":  [ { "faultId": "…", "code": "PNL_HOTSPOT", "name": "Điểm nóng", "description": "…", "treatment": "COVERED" } ],
  "excludedFaults": [ { "faultId": "…", "code": "PNL_IMPACT", "name": "Va đập", "description": "…", "treatment": "EXCLUDED" } ] }
```

Display rules:
- One row per item, grouped by `category`.
- Show `durationMonths` together with `startRule`.
- Show `coveredFaults` and `excludedFaults` as two lists.
- When `state = INCOMPLETE`, show a warning and the `missingPolicyLines`; the contract cannot be finalized or signed until it is fixed.
- The schedule is frozen with the signing content; what both parties sign is what is displayed.

### `paymentPlan` (inside `GET /api/customers/me/contracts/{id}` and `GET /api/contracts/{id}`)

```json
{ "plan": "DEPOSIT_30_BALANCE_70", "termsVersion": "…", "stage": "SIGNED_AWAITING_DEPOSIT", "total": 57000000, "paid": 0, "outstanding": 57000000,
  "depositPaid": false, "paperSigned": false, "readyForInstallation": false, "fullyPaid": false, "overdue": false, "nextDueAt": null,
  "ownershipStatus": "…", "termsPendingLegalReview": false, "legalReviewRequired": false,
  "installments": [ { "installmentId": "…", "sequence": 1, "kind": "DEPOSIT", "percent": 30, "amount": 17100000, "status": "DUE", "openedAt": "…",
                      "dueAt": null, "overdue": false, "paidAt": null, "paidAmount": null, "paidLate": false, "settledPaymentAttemptId": null,
                      "allocation": { "sequence": 1, "amount": 17100000, "installation": 15000000, "maintenancePackages": 2100000, "disasterPackages": 0 } } ],
  "signature": null, "collection": null }
```

### `InstallmentPaymentView`

Returned by the installment payment routes.

```json
{ "contractId": "…", "contractNumber": "HD-2026-000123", "installmentId": "…", "sequence": 1, "kind": "DEPOSIT", "amount": 17100000, "currency": "VND",
  "installmentStatus": "DUE", "dueAt": null, "overdue": false, "paidAt": null, "paidLate": false, "paymentState": "AWAITING_CASH_CONFIRMATION",
  "current": { "paymentAttemptId": "8f0c…", "contractId": "…", "orderCode": 1765512345, "amount": 17100000, "currency": "VND", "status": "PENDING",
               "checkoutUrl": null, "qrCode": null, "expiresAt": null, "paidAt": null, "providerReference": null, "failureReason": null,
               "createdAt": "…", "method": "CASH", "amountPaid": null, "confirmedByUserId": null, "evidenceFileId": null, "confirmationNote": null },
  "attempts": [ ], "contractTotal": 57000000, "installationTotal": 50000000, "servicePackagesTotal": 7000000,
  "allocation": { }, "currentCashReceipt": null, "cashReceipts": [] }
```

- For `ONLINE`, `current.checkoutUrl`, `qrCode` and `expiresAt` are filled (PayOS, unchanged).
- After a technician cash confirmation: `current.status = "PAID"`, `confirmedByUserId` = the technician, `providerReference` = the reference, `evidenceFileId = null`.

---

# Part B — Mobile

## B.1 Technician app

### B.1.1 Prepare, correct and finalize the contract (the technician who made the on-site sale)

| Action | Route | Body |
|---|---|---|
| Read | `GET /api/technician/contracts/{contractId}/technical-review` | – |
| Edit the supplement | `PUT /api/technician/contracts/{contractId}/technical-review/supplement` | `{ "expectedRevision": 7, "supplement": { "representativeName": "Trần Văn B" } }` |
| **Finalize for signing** | `POST /api/technician/contracts/{contractId}/technical-review/submit` | `{ "expectedRevision": 7 }` |
| Warranty schedule | `GET /api/contracts/{contractId}/warranty-schedule` | – |

- All three write responses return `ContractTechnicalReviewView`.
- Relabel the old "Submit for approval" button to **Finalize for signing** (Vietnamese: "Hoàn tất để ký"). It is enabled when `allowedActions.canSubmit`.
- **Finalize** is allowed from `DRAFT`, from `RETURNED`, and from a finalized contract nobody has signed yet. After it, the customer receives `CONTRACT_READY_FOR_SIGNATURE`.
- Finalize errors:

  | Code | HTTP | Meaning |
  |---|---|---|
  | `CONTRACT_SURVEY_NOT_FEASIBLE` (`details.missingAssessment`) | 409 | complete the survey assessment |
  | `CONTRACT_WARRANTY_POLICY_MISSING` (`details.missingPolicyLines`) | 409 | Admin must activate the warranty policies |
  | `CONTRACT_STALE_REVISION` (`details.currentRevision`) | 409 | reload |
  | `CONTRACT_INVALID_STATE` | 409 | the customer already signed; only the Manager can reject now |

- **After a Manager rejection:**
  - you receive `CONTRACT_REJECTED_BY_MANAGER`;
  - the view shows `review.status = "RETURNED"` and `review.reason`;
  - edit, then finalize again: both parties sign the new version.
- After the countersignature you receive `CONTRACT_SIGNED_IN_APP`.

### B.1.2 Open a payment on site (installments)

- `POST /api/technician/contracts/{contractId}/installments/{sequence}/payment` with `{ "method": "CASH" }` or `{ "method": "ONLINE" }`, returning `InstallmentPaymentView`.
- Also available: `GET …/installments/{sequence}/payment` and `POST …/installments/{sequence}/payment/cancel`.
- Deposit (`sequence` 1) before both signatures → `409 CONTRACT_INSTALLMENT_NOT_PAYABLE`.

### B.1.3 Confirm cash received (replaces "Send receipt")

Remove the receipt photo and receipt number screens, and the "rejected receipt — resend" flow. Use one screen:
- the amount, prefilled with the amount due and read-only;
- an optional reference;
- an optional note;
- a **Confirm cash received** button ("Xác nhận đã nhận tiền mặt").

| What is being paid | Route | Response |
|---|---|---|
| 30 % / 70 % installment | `POST /api/technician/contracts/{contractId}/installments/{sequence}/payment/cash/confirm` | `InstallmentPaymentView` |
| After-sales quotation (repair, maintenance, warranty / disaster remainder) | `POST /api/technicians/me/after-sales/quotations/{quotationId}/payment/cash/confirm` | `ServiceQuotationPaymentView` |
| Standalone service-package order (maintenance, per-panel disaster protection) | `POST /api/technicians/me/after-sales/projects/{projectId}/package-payments/{attemptId}/cash/confirm` | `PackagePaymentView` |

Request (all three routes):

```json
{ "paymentAttemptId": "8f0c…", "amount": 17100000, "paymentReference": "PT-000123", "note": "Khách trả đủ tiền mặt" }
```

- `paymentAttemptId` is required for installments and quotations: use `current.paymentAttemptId`. On the package route it is optional but must equal `{attemptId}`.
- `amount` is required and must equal exactly the amount due.
- `paymentReference` is optional, at most 100 characters and unique among cash payments. If omitted, the server uses `CASH-{orderCode}`.
- `note` is optional, at most 500 characters.

Responses:

```json
// installment
{ "isSuccess": true, "data": { "sequence": 1, "kind": "DEPOSIT", "amount": 17100000, "installmentStatus": "PAID", "paymentState": "PAID",
  "paidAt": "2026-12-12T10:04:00+07:00", "current": { "paymentAttemptId": "8f0c…", "method": "CASH", "status": "PAID", "amount": 17100000,
  "amountPaid": 17100000, "providerReference": "PT-000123", "confirmedByUserId": "<technician id>", "evidenceFileId": null } } }
// quotation
{ "isSuccess": true, "data": { "quotationId": "…", "version": 2, "quotationStatus": "PAID", "customerAmount": 1200000, "nothingToPay": false,
  "current": { "status": "PAID", "method": "CASH" }, "currentCashReceipt": null, "cashReceipts": [] } }
// package
{ "isSuccess": true, "data": { "paymentAttemptId": "…", "contractId": "…", "amount": 3500000, "paymentState": "PAID", "receiptStatus": null,
  "payment": { "status": "PAID", "method": "CASH" }, "packages": [ ], "currentCashReceipt": null, "cashReceipts": [] } }
```

- Settlement is atomic: the attempt is PAID, every item line is settled, and the installment / quotation / package is PAID.
- **Idempotent.** The same technician resending the same amount for an attempt already paid gets `200` with the same data, and nothing is written twice. Concurrent confirmations settle exactly once.

Errors:

| Code | HTTP | UI |
|---|---|---|
| `VALIDATION_FAILED` (`details.amount` / `paymentAttemptId` / `paymentReference` / `note`) | 400 | field errors |
| `PAYMENT_CASH_AMOUNT_MISMATCH` (`details.expected`, `details.received`) | 409 | "Số tiền phải đúng {expected}" |
| `PAYMENT_CASH_NOT_SELECTED` | 409 | cancelled / expired / replaced / not cash: reload |
| `PAYMENT_ALREADY_PAID` | 409 | paid by someone else or with another amount: reload |
| `PAYMENT_CASH_RECEIPT_DUPLICATE` | 409 | reference already used: change it |
| `PAYMENT_CASH_RECEIPT_CONTEXT_MISMATCH` | 409 | stale screen: reload |
| `CONTRACT_NOT_FOUND` / `SERVICE_QUOTATION_NOT_FOUND` / `AFTER_SALES_PROJECT_NOT_FOUND` | 404 | not assigned to you |
| `CONTRACT_INSTALLMENT_NOT_FOUND` | 404 | wrong sequence |
| `ENDPOINT_RETIRED` (any old `…/cash-receipt` POST) | 410 | update the app |

Who may confirm:
- an installment: the technician of the on-site sale (latest completed survey);
- a quotation: a technician with a live visit on the request;
- a package order: the installation's technician.

Everyone else gets 404.

If `currentCashReceipt.status == "SUBMITTED"` (pre-V4), show its `receiptNumber` and `amount` on the confirmation screen: the customer already declared paying. Confirming closes the receipt.

**No upload.** `POST /api/files/presigned-upload` with `purpose: "PAYMENT_EVIDENCE"` answers `403 FILE_UPLOAD_NOT_ALLOWED` for a technician. Remove the photo picker.

### B.1.4 Paper pages (legacy only)

`POST /api/technician/contracts/{id}/signature-set`, `PUT …/signature-set/pages/{n}` and `POST …/signature-set/finalize` work only for legacy deposit-first contracts (`status = AWAITING_SIGNATURE`). New contracts answer `409 CONTRACT_INVALID_STATE` ("signed in the app"). Hide the flow unless `status == AWAITING_SIGNATURE`.

## B.2 Customer app

### B.2.1 Review and sign

1. `GET /api/customers/me/contracts/{contractId}/signing` returns a `SigningPackageView`. Show:
   - `signingContent`, including the warranty schedule;
   - `statement.text`, plus the PDF link once it exists.
2. The **Sign** button is enabled when `state == "AWAITING_CUSTOMER_SIGNATURE"` and `blockers` is empty.
3. Upload the handwritten signature image (`CONTRACT_SIGNATURE`, PNG/JPEG ≤ 2 MB):
   - `POST /api/files/presigned-upload` with `{ "purpose": "CONTRACT_SIGNATURE", "fileName": "sign.png", "contentType": "image/png", "sizeBytes": 23110 }`;
   - PUT the file to the returned URL;
   - `POST /api/files` to register the uploaded object (same flow as every other upload; it verifies the file);
   - `POST /api/files/{fileId}/verify` retries the verification only if the file stayed `PENDING_VERIFICATION`.
4. `POST /api/customers/me/contracts/{contractId}/signing/sign`:

   ```json
   { "documentHash": "<package.documentHash>", "approvedRevision": 9, "acceptTerms": true,
     "acceptanceStatementVersion": "CONTRACT-SIGNING-V3-2026-12-11", "signatureFileId": "<verified file id>" }
   ```

   The response is the package, with `state = "AWAITING_COMPANY_SIGNATURE"` ("Đang chờ SmartSolar ký xác nhận").
5. **Withdraw**, allowed before the countersignature only: `POST …/signing/withdraw` with `{ "reason": "…", "signingSession": 1 }`.
6. **Reset answer**, used when a Manager asks for a signing reset: `POST …/signing/reset-answer` with `{ "confirm": true, "signingSession": 1, "resetRequestId": "…" }`.

Sign errors:

| Code | HTTP | UI |
|---|---|---|
| `CONTRACT_SIGNING_NOT_READY` (`details.blockers`) | 409 | show the blockers |
| `CONTRACT_SIGNING_DOCUMENT_CHANGED` | 409 | the content changed: reload and read again |
| `CONTRACT_SIGNING_ALREADY_SIGNED` | 409 | reload |
| `CONTRACT_SIGNING_TERMS_VALIDATION_FAILED` | 400 | `acceptTerms` / statement version missing |

### B.2.2 After the countersignature: PDF, deposit and tracking

- **PDF:**
  - `GET …/signing/final-document` gives the status: `PENDING`, then `GENERATED` or `FAILED`;
  - `GET …/signing/final-document/url?disposition=inline|attachment` returns the signed PDF (both signatures, generated from the frozen snapshot).
- **Deposit:** show the button only when `paymentPlan.stage == "SIGNED_AWAITING_DEPOSIT"`.
  - `POST /api/customers/me/contracts/{contractId}/installments/1/payment` with `{ "method": "ONLINE" }` or `{ "method": "CASH" }`.
  - `ONLINE` returns PayOS `checkoutUrl` / `qrCode` (unchanged).
  - `CASH` shows "Kỹ thuật viên sẽ xác nhận khi nhận tiền" (no receipt, no staff review).
  - Before both signatures: `409 CONTRACT_INSTALLMENT_NOT_PAYABLE` ("Hợp đồng cần được hai bên ký trước khi đặt cọc").
  - Also: `GET …/installments/{sequence}/payment` and `POST …/installments/{sequence}/payment/cancel`. Cancel is refused with `PAYMENT_CASH_RECEIPT_UNDER_REVIEW` while a pre-V4 receipt is open.
- **Balance (70 %):** the same routes with `sequence = 2`, once `stage == "BALANCE_DUE"`. Show the `dueAt` deadline (72 h).
- **Warranty schedule:** `GET /api/customers/me/contracts/{contractId}/warranty-schedule`.
- **After a Manager rejection** the customer gets `CONTRACT_RETURNED_FOR_CORRECTION`. The package is `NOT_READY` until the technician finalizes again; then the customer signs the new version. The old signature shows as `WITHDRAWN`.

### B.2.3 Disaster protection / maintenance bought in cash

`POST /api/customers/me/after-sales/purchases`:

```json
{ "contractId": "…", "maintenancePackageId": null, "disasterPackageId": "<per-panel package>", "includeContract": false, "paymentMethod": "CASH" }
```

- Disaster protection is sold per panel and covers every panel of the contract.
- The installation's technician confirms the cash on the package route (B.1.3).
- Read the status with `GET /api/customers/me/after-sales/package-payments/{attemptId}`.

---

# Part C — Web

## C.1 Customer portal

Same endpoints, bodies and errors as B.2: signing, PDF, deposit and balance, warranty schedule, purchases.

## C.2 Manager

### Countersignature queue

`GET /api/manager/contracts/technical-reviews?status=AWAITING_COUNTERSIGNATURE&page=1&pageSize=20`:

```json
{ "items": [ { "contractId": "…", "contractNumber": "HD-2026-000123", "status": "DRAFT", "technicalReviewStatus": "PENDING_REVIEW", "round": 1,
  "submittedAt": "…", "totalAmount": 57000000, "currency": "VND", "revision": 12 } ], "page": 1, "pageSize": 20, "totalItems": 1, "totalPages": 1 }
```

- The default `status` is `AWAITING_COUNTERSIGNATURE`: the customer has signed and the Manager is next.
- Other filters: `PENDING_REVIEW` (all finalized), `RETURNED`, `DRAFT`, `APPROVED` (countersigned).

### Review screen

- `GET /api/manager/contracts/{contractId}/technical-review` returns the content, the warranty schedule and `allowedActions` (`canCountersign`, `canReject`).
- `GET /api/contracts/{contractId}/signing` returns the staff package: `documentHash`, `approvedRevision`, the customer signature and `blockers`.

### Countersign (= approve)

`POST /api/contracts/{contractId}/signing/company-sign`:
- The body is the same as the customer sign, with the Manager's own verified `CONTRACT_SIGNATURE` image.
- Requires:
  - the **Manager** role (any other role: `403 AUTH_FORBIDDEN`);
  - an **active signatory authorization**; without one: `409 CONTRACT_SIGNATORY_NOT_AUTHORIZED`, shown as "Bạn chưa được ủy quyền ký hợp đồng — liên hệ Admin".
- Re-validated at signing time:
  - the finalized content is current;
  - the survey is feasible and complete;
  - every line has an active warranty policy;
  - the company identity is configured;
  - the customer-signed snapshot is intact.
- Errors:
  - `CONTRACT_SIGNING_CUSTOMER_FIRST` (the customer has not signed);
  - `CONTRACT_SIGNING_NOT_READY` (`details.blockers`);
  - `CONTRACT_SIGNING_DOCUMENT_CHANGED`;
  - `CONTRACT_SIGNING_ALREADY_SIGNED`.
- Success: `state = "SIGNED_IN_APP"`, contract `SIGNED`. The deposit becomes payable and PDF generation starts (`finalDocument.status = "PENDING"`).

### Reject (new)

`POST /api/contracts/{contractId}/signing/reject` — Manager only:

```json
{ "reason": "Sai số lượng tấm pin", "expectedRevision": 12 }
```

- `reason` is required, at most 1000 characters. When missing: `409 CONTRACT_REJECTION_REASON_REQUIRED`.
- `expectedRevision` is optional. A mismatch gives `409 CONTRACT_STALE_REVISION` (`details.currentRevision`).
- `409 CONTRACT_INVALID_STATE` when the contract is not finalized or is already countersigned. `409 CONTRACT_PAYMENT_OPEN` when a legacy deposit payment is open.
- Effect:
  - the contract goes back to the technician (`review.status = RETURNED`, `reason`);
  - the customer signature becomes `WITHDRAWN` (kept);
  - a new signing session starts; both must sign again.

  The response is the staff signing package.

### Other

- Signing reset request: `POST /api/contracts/{id}/signing/reset-request` with `{ "reason": "…", "signingSession": 1 }` (Manager / Admin). The customer must agree.
- PDF retry: `POST /api/contracts/{id}/signing/final-document/retry` (Manager / Admin).
- Readiness view: `GET /api/admin/business-v3/readiness` (Admin / Manager). `checks[].code = "COMPANY_SIGNATORY"` is ready only when at least one **active Manager** holds an authorization.
- Remove **Approve** and **Return**: `POST /api/manager/contracts/{id}/technical-review/approve` and `…/return` answer `410 ENDPOINT_RETIRED`.

## C.3 Sales / payment desk

- **Remove** the "Cash receipts to review" actions and any Sales cash-confirmation form.
- Keep the read-only screens:
  - `GET /api/manager/payments`;
  - `GET /api/contracts/{id}/payments`;
  - `GET /api/manager/payments/cash-receipts`, `…/{receiptId}` and `…/{receiptId}/evidence/url` (Sales, Manager, Admin).
- Show who confirmed cash with `confirmedByUserId`, now a technician.
- `POST /api/manager/payments/cash-receipts/{id}/accept|reject` answer `410 ENDPOINT_RETIRED`.

## C.4 Admin

### Company signatories (Manager accounts only)

| Route | Body | Result |
|---|---|---|
| `GET /api/admin/contract-signatories` | – | list (active and revoked) |
| `POST /api/admin/contract-signatories` | `{ "userId": "…", "title": "Giám đốc kỹ thuật", "mandateReference": "UQ-2026-01" }` | `201` + `SignatoryView` |
| `POST /api/admin/contract-signatories/{signatoryId}/revoke` | `{ "reason": "…" }` | `200` + `SignatoryView` |

`SignatoryView`:

```json
{ "signatoryId": "…", "userId": "…", "title": "Giám đốc kỹ thuật", "mandateReference": "UQ-2026-01", "authorizedByUserId": "…", "authorizedAt": "…", "revokedAt": null, "revokeReason": null }
```

- `409 CONTRACT_SIGNATORY_NOT_AUTHORIZED` when the target is not an active Manager or already holds an active authorization.
- `400` on a blank title.
- Non-Admin callers get `403`.
- A revoked Manager is authorized again with a new POST.
- An authorization held by an Admin from V3 stays listed but no longer signs, is not notified and does not count as ready. Revoke it.

### Legacy 100 % contracts only

`POST /api/manager/payments/{attemptId}/cash/confirm` and `POST /api/contracts/{id}/payments/cash/confirm`:
- Admin only (Sales and Manager get 403);
- body `{ "amount": 57000000, "receiptReference": "PT-1", "evidenceFileId": "…", "note": "…" }`;
- any installment, quotation or package attempt answers `409 PAYMENT_CASH_CONFIRMED_BY_TECHNICIAN`.

---

# Part D — Realtime (SignalR), retired endpoints and authorization

## D.1 SignalR

- Hub: `/hubs/realtime` (JWT via `accessTokenFactory`). It is enabled only when the server runs with `Realtime__Enabled=true`.
- Method: `realtime`. Envelope:

  ```json
  { "version": 1, "eventId": "<notification id>", "eventType": "NotificationCreated", "source": "IN_APP", "notificationType": "CONTRACT_SIGNED_IN_APP",
    "resourceType": "Notification", "resourceId": "<notification id>", "occurredAt": "2026-12-12T03:15:00Z" }
  ```

- It is an invalidation signal only: no text, amounts or contract content.
- On every event and on every reconnect:
  - refetch the notification list (customer: `GET /api/customers/me/after-sales/notifications`);
  - refetch the contract, signing or payment view on screen.
- De-duplicate on `eventId`. Events are sent only after the transaction commits.

| `notificationType` | Recipient | When |
|---|---|---|
| `CONTRACT_READY_FOR_SIGNATURE` (new) | customer | technician finalized |
| `CONTRACT_AWAITING_COMPANY_SIGNATURE` | active authorized Managers | customer signed |
| `CONTRACT_SIGNED_IN_APP` | technician | Manager countersigned |
| `CONTRACT_PAPER_SIGNED` (text mentions the deposit when unpaid) | customer | contract signed |
| `CONTRACT_REJECTED_BY_MANAGER` (new; message contains the reason) | technician | Manager rejected |
| `CONTRACT_RETURNED_FOR_CORRECTION` (new) | customer | Manager rejected |
| `CONTRACT_SIGNING_RESET_REQUESTED` / `_CONFIRMED` / `_DECLINED` | customer / staff | signing reset flow |
| `CONTRACT_DEPOSIT_RECEIVED` | customer | deposit settled (PayOS or technician cash) |
| `CONTRACT_BALANCE_DUE` / `CONTRACT_BALANCE_OVERDUE` / `CONTRACT_FULLY_PAID` | customer | balance lifecycle (unchanged) |

No receipt-review notification is emitted any more.

## D.2 Retired endpoints (410 `ENDPOINT_RETIRED`)

| Route | Replacement |
|---|---|
| `POST /api/manager/contracts/{id}/technical-review/approve` | `POST /api/contracts/{id}/signing/company-sign` |
| `POST /api/manager/contracts/{id}/technical-review/return` | `POST /api/contracts/{id}/signing/reject` |
| `POST /api/technician/contracts/{id}/installments/{seq}/payment/cash-receipt` | `…/payment/cash/confirm` |
| `POST /api/technicians/me/after-sales/quotations/{id}/payment/cash-receipt` | `…/payment/cash/confirm` |
| `POST /api/technicians/me/after-sales/projects/{projectId}/package-payments/{attemptId}/cash-receipt` | `…/cash/confirm` |
| `POST /api/manager/payments/cash-receipts/{id}/accept` and `…/reject` | none: the technician confirms |
| `POST /api/customers/me/contracts/{id}/signed-document` | in-app signing |

**Still readable (history):** the receipt GET routes and `…/cash-receipts/{receiptId}/evidence/url`.

## D.3 Authorization matrix

| Action | Customer | Technician | Sales | Manager | Admin |
|---|---|---|---|---|---|
| Finalize / supplement the contract | – | ✔ own sale | – | – | – |
| Sign as customer / withdraw | ✔ own | – | – | – | – |
| Countersign | – | – | – | ✔ + authorization | ✖ |
| Reject a finalized contract | – | – | – | ✔ | ✖ |
| Choose CASH / ONLINE (installments) | ✔ | ✔ on site | – | – | – |
| Confirm cash (installment / quotation / package) | – | ✔ assigned only | ✖ | ✖ | ✖ |
| Confirm cash of a legacy 100 % contract | – | – | ✖ | ✖ | ✔ |
| Read the payment desk / receipt history | – | – | ✔ | ✔ | ✔ |
| Authorize / revoke signatories | – | – | – | – | ✔ (targets: Managers) |
| Upload `PAYMENT_EVIDENCE` | – | ✖ | ✖ (no refunds since 2026-12-12) | – | ✔ (legacy 100 % cash) |

## D.4 Checklist

- **Mobile technician:**
  - remove the receipt form and the resend flow;
  - add **Confirm cash received** (three routes);
  - relabel to **Finalize for signing**;
  - show the rejection reason;
  - hide paper pages unless `AWAITING_SIGNATURE`.
- **Customer (mobile and web):**
  - signing now comes before the deposit;
  - add the `SIGNED_AWAITING_DEPOSIT` stage;
  - hide the deposit until both have signed;
  - cash wording: "the technician confirms";
  - show the warranty schedule;
  - show the signed PDF.
- **Manager web:**
  - the queue defaults to `AWAITING_COUNTERSIGNATURE`;
  - put Countersign and Reject (with a reason) on one screen;
  - remove Approve / Return.
- **Sales web:** remove the receipt actions and the cash confirmation; keep the read-only history.
- **Admin web:**
  - signatory authorization accepts Managers only;
  - cash confirm only for legacy 100 % contracts;
  - check readiness (`COMPANY_SIGNATORY`).
