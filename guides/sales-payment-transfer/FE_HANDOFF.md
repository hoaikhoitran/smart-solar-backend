# FE handoff — Cash payment confirmation moved from Manager to Sales (backend 2026-11-29)

This document is split in two:
- **Backend facts.** What the API does once this backend release is deployed, verified by backend HTTP tests with real JWT accounts.
- **Proposed FE work.** The work a frontend agent still has to do. None of it is implemented; no FE file was changed, and FE build, tests and visual review were **NOT RUN**.

## 1. Backend facts

### 1.1 Who may do what

| Capability | Sales | Manager | Admin | Technician | Customer |
| --- | --- | --- | --- | --- | --- |
| Payment desk reads: attempts list, receipt list / detail / photo URL, contract payment view | ✅ | ✅ (read-only) | ✅ | ❌ 403 | ❌ 403 |
| Direct cash confirmation (contract route and attempt route) | ✅ | ❌ **403** | ✅ fallback | ❌ 403 | ❌ 403 |
| Technician receipt accept / reject | ✅ | ❌ **403** | ✅ fallback | ❌ 403 | ❌ 403 |
| Upload `PAYMENT_EVIDENCE` (`POST /api/files/presigned-upload`) | ✅ | ❌ **403 `FILE_UPLOAD_NOT_ALLOWED`** | ✅ | ✅ (own receipts) | ❌ 403 |
| Technician receipt submit / photo (technician routes) | ❌ | ❌ | ❌ | ✅ assigned only | ❌ |
| Unapplied money / refunds, collection legal review / resolve, admin finance, signature-set staff upload, installation project / acceptance | ❌ (unchanged) | unchanged | unchanged | unchanged | unchanged |

Anonymous callers get 401 on every route.

**Multi-role tokens.** The token carries every role of the account, and a route accepts the call when **any** of those roles is allowed. This is the existing behaviour; it was not changed.

| Token roles | Cash writes |
| --- | --- |
| Sales + Manager | Allowed (through Sales) |
| Manager + Technician | 403 |
| Admin + Manager | Allowed (through Admin) |

A revoked token (`av` changed) or a disabled account gets 401.

### 1.2 Routes

All routes, methods, request bodies, response bodies, error codes and paging are unchanged. Only the role lists changed.

| Method | Route | Roles | Response `data` |
| --- | --- | --- | --- |
| GET | `/api/contracts/{contractId}/payments` | Sales, Manager, Admin | `ContractPaymentView` |
| POST | `/api/contracts/{contractId}/payments/cash/confirm` | Sales, Admin | `PaymentAttemptView` (legacy 100 % contracts only; a 30/70 contract answers 409 `PAYMENT_CONTRACT_HAS_INSTALLMENTS`) |
| GET | `/api/manager/payments?method=CASH\|ONLINE&status=&from=&to=&page=&pageSize=` | Sales, Manager, Admin | paged `StaffPaymentAttemptView` |
| POST | `/api/manager/payments/{attemptId}/cash/confirm` | Sales, Admin | `PaymentAttemptView` |
| GET | `/api/manager/payments/cash-receipts?status=&kind=INSTALLMENT\|SERVICE_QUOTATION&page=&pageSize=` | Sales, Manager, Admin | paged `StaffCashReceiptView` |
| GET | `/api/manager/payments/cash-receipts/{receiptId}` | Sales, Manager, Admin | `StaffCashReceiptDetail` (`current`, `history`, `lines`) |
| GET | `/api/manager/payments/cash-receipts/{receiptId}/evidence/url?disposition=inline\|attachment` | Sales, Manager, Admin | `AttachedFileUrlView` (`id`, `url`, `expiresAt`, `disposition`, `contentType`, `fileName`), sent with `Cache-Control: no-store` |
| POST | `/api/manager/payments/cash-receipts/{receiptId}/accept` | Sales, Admin | `PaymentAttemptView` |
| POST | `/api/manager/payments/cash-receipts/{receiptId}/reject` | Sales, Admin | `CashReceiptView` |

`/api/manager/payments` keeps its historical path: the name of the path is not the authorization.

### 1.3 Request bodies (unchanged)

**Direct cash** (`CashConfirmationRequest`, both confirm routes):

```json
{ "amount": 15000000, "receiptReference": "PT-2026-001", "evidenceFileId": "c84185f8-dcdc-4f23-a09d-bc0eea82bb35", "note": "Đã đối chiếu tiền mặt" }
```

- `amount` must equal the amount due shown by the API, otherwise 409 `PAYMENT_CASH_AMOUNT_MISMATCH`.
- `receiptReference` is required, at most 100 characters, and unique (409 `PAYMENT_CASH_RECEIPT_DUPLICATE`).
- `evidenceFileId` is required: a VERIFIED `PAYMENT_EVIDENCE` file registered **by the same Sales or Admin user**. Accepted types are PDF, JPEG, PNG and WebP, up to 15 MB.
- For a 30/70 installment, use the **attempt route** of the installment's open CASH payment.
- While a technician receipt of that payment is `SUBMITTED`, a direct confirmation answers 409 `PAYMENT_CASH_RECEIPT_UNDER_REVIEW`.

**Accept** (`CashReceiptReviewRequest`): `{ "revision": 1, "note": "Đã đối chiếu phiếu thu" }`. The note is optional, at most 500 characters.

**Reject**: `{ "revision": 1, "reason": "Ảnh phiếu thu bị mờ, cần chụp lại" }`. The reason is required, 1–500 characters after trimming.

For both:
- `revision` is `receipt.revision` of the receipt being reviewed.
- Never send `amount`, `evidenceFileId`, `confirmedByUserId` or `reviewedByUserId`. The server takes the actor from the JWT, and the amount and evidence from the stored receipt.

### 1.4 Errors (unchanged codes)

| HTTP | Code |
| --- | --- |
| 400 | `VALIDATION_FAILED` (`details.amount`, `receiptReference`, `evidenceFileId`, `note`, `reason`, `revision`, `method`, `status`, `kind`, `disposition`) |
| 400 | `FILE_WRONG_PURPOSE`, `FILE_TYPE_NOT_ALLOWED`, `FILE_TOO_LARGE` |
| 401 | Not signed in, expired, revoked or disabled |
| 403 | Role not allowed (**Manager on every cash write**); `FILE_NOT_OWNED`; `FILE_UPLOAD_NOT_ALLOWED` |
| 404 | `PAYMENT_ATTEMPT_NOT_FOUND`, `PAYMENT_CONTRACT_NOT_FOUND`, `PAYMENT_CASH_RECEIPT_NOT_FOUND`, `FILE_NOT_FOUND` |
| 409 | `FILE_NOT_VERIFIED`, `PAYMENT_ALREADY_PAID`, `PAYMENT_CASH_NOT_SELECTED`, `PAYMENT_CASH_AMOUNT_MISMATCH`, `PAYMENT_CASH_RECEIPT_DUPLICATE`, `PAYMENT_CASH_RECEIPT_UNDER_REVIEW`, `PAYMENT_CASH_RECEIPT_NOT_REVIEWABLE`, `PAYMENT_CASH_RECEIPT_STALE`, `PAYMENT_CASH_ITEM_NOT_PAYABLE`, `PAYMENT_CONTRACT_HAS_INSTALLMENTS` |

Every error uses the envelope `{ isSuccess, traceId, data, error: { code, message, details, fieldErrors } }`.

### 1.5 Audit fields

- **`PaymentAttemptView.confirmedByUserId`.** The Sales or Admin user who confirmed or accepted. This field is only visible to staff.
- **`CashReceiptView.reviewedByUserId` / `reviewedAt` / `reviewReason`.** The reviewer. `collectedByUserId` is always the technician who took the cash.
- **History.** Records made by Managers before this release keep their Manager user ids. Nothing was rewritten.
- **Photo URL audit.** Opening an installment receipt photo writes a contract access audit row with `actorRole` = `SALES`, `MANAGER` or `ADMIN`: the strongest payment-desk authority the caller holds, in the order Admin, Sales, Manager. Before this release it was always recorded as `MANAGER` or `ADMIN`.

### 1.6 Unchanged behaviour

- 30/70 amounts and the 72 h balance deadline.
- PayOS: only the signed webhook or reconciliation marks a payment paid; the browser return never does.
- Settlement, expiry hold, unapplied money (`REVIEW_REQUIRED` line plus refund record), technician routes and their assignment checks.
- Packages and legacy 100 % contracts.
- Refunds and unapplied money stay with Manager / Admin (`/api/manager/after-sales/unapplied-money`). **Sales has no refund API access.**

### 1.7 Migration and realtime

- **Migration:** none. No schema, entity, mapping or snapshot change.
- **Realtime:** unchanged (`/hubs/realtime`, method `realtime`, envelope v1).
  - A Sales confirmation still produces the existing customer notification, for example `CONTRACT_DEPOSIT_RECEIVED`, delivered to that customer only, after the commit.
  - **No event tells Sales that a receipt was submitted or reviewed.** Those actions write no notification row. The Sales queue must keep polling.

## 2. Proposed FE work (not implemented)

1. **Sales portal (`/ops`).** Add the payment desk and the cash receipt queue by **reusing the existing Manager/Admin payment and receipt pages and their current design**, mounted for the Sales role:
   - direct cash confirmation with an evidence upload;
   - accept and reject.
2. **Manager pages: read-only.** Hide or disable the confirm, accept and reject buttons and the evidence upload. Keep the lists, details and photos.
3. **Admin pages:** keep the actions as a fallback.
4. **Old Manager clients.** After the backend release, a Manager who clicks an old button gets **403**. Show the existing "not allowed" message and refetch. The backend has **no bypass**; do not ask for one.
5. **Polling:** keep polling the receipt queue (no realtime event for receipts). Refetch after every action and on window focus.
6. **Unapplied money:** link Sales to nothing new. A `REVIEW_REQUIRED` line in `lines` is shown as information, and the follow-up stays with Manager / Admin.
7. **Release window:** deploy the FE together with this backend release, or immediately after it, so that Manager users do not see dead buttons.

Not run: FE build, FE unit and e2e tests, visual review, cross-repository browser E2E.
