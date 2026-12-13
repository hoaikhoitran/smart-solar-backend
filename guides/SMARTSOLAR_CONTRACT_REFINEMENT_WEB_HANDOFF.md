# SmartSolar Web — contract, survey, approval and session refinement (backend 2026-12-13)

Backend baseline `a82c8bb`. No database migration is needed; the latest migration is still `20261212194100_FinalSchemaCleanup`. Every response uses the usual `ApiResponse` envelope.
Web reference checked: `b3e1902`. Keep the existing UI design: only the items below change.

## 1. Authentication: absolute 24-hour session (all roles)

| Route | Change |
|---|---|
| `POST /api/auth/login` | `refreshTokenExpiresAt` is now the **absolute session end** (login + 24 h). `accessTokenExpiresAt` stays about 15 min, and never later than the session end minus 30 s |
| `POST /api/auth/refresh` | Rotation still returns a new pair, but `refreshTokenExpiresAt` **stays the same** (rotation never extends the session). Near the end, the new access token ends at the session end − 30 s. After the session end: **401 `AUTH_REFRESH_TOKEN_INVALID`** |
| `POST /api/auth/logout` | Unchanged (revokes immediately) |

Client rules:
- Keep refreshing on 401 as today. When refresh answers 401 `AUTH_REFRESH_TOKEN_INVALID`, clear the tokens and go to the login screen.
- Optionally show "Phiên đăng nhập sẽ hết hạn lúc HH:mm" from `refreshTokenExpiresAt`.
- Never schedule a refresh after `refreshTokenExpiresAt`.
- **Existing sessions:** a refresh token issued before the deploy (up to 14 days) is capped at 24 h from its first refresh after the deploy, then behaves the same.

## 2. Manager contract review

| Action | Route (role) | Body | Result / errors |
|---|---|---|---|
| Review the contract | `GET /api/manager/contracts/{contractId}/technical-review` (Manager), `GET /api/contracts/{contractId}/signing` (staff signing package) | – | `allowedActions.canCountersign` / `canReject`; `review.status` / `review.reason` / `review.round` |
| Approve = countersign | `POST /api/contracts/{contractId}/signing/company-sign` (Manager with an active signatory authorization) | `{ documentHash, approvedRevision, acceptTerms: true, acceptanceStatementVersion, signatureFileId, reviewNote? }` | **New:** optional `reviewNote` (≤ 1000 characters; stored with the decision). Errors:<br>• `CONTRACT_SIGNING_CUSTOMER_FIRST` (customer has not signed the current session)<br>• `CONTRACT_SIGNATORY_NOT_AUTHORIZED`<br>• `CONTRACT_SIGNING_DOCUMENT_CHANGED`<br>• `CONTRACT_SIGNING_NOT_READY` (`details.blockers`)<br>• `CONTRACT_SIGNING_ALREADY_SIGNED` (duplicate) |
| Reject | `POST /api/contracts/{contractId}/signing/reject` (Manager) | `{ reason, expectedRevision? }` | Reason required; empty or whitespace-only → 409 `CONTRACT_REJECTION_REASON_REQUIRED` (existing code and status). Other errors:<br>• `CONTRACT_STALE_REVISION`<br>• `CONTRACT_INVALID_STATE` (already rejected, or countersigned)<br>• `CONTRACT_PAYMENT_OPEN` |

On approval the contract becomes SIGNED with review APPROVED, and the deposit opens. Notifications:
- customer: `CONTRACT_PAPER_SIGNED`;
- technician: `CONTRACT_SIGNED_IN_APP`.

On rejection the review becomes RETURNED and the customer's signature is withdrawn (kept as evidence). Notifications:
- **customer** `CONTRACT_RETURNED_FOR_CORRECTION`: "Hợp đồng {số} chưa được phê duyệt. Lý do: {lý do}. …";
- **technician** `CONTRACT_REJECTED_BY_MANAGER`: "… chưa được phê duyệt, cần chỉnh sửa. Lý do: {lý do}".

Both arrive in the notification list and over SignalR.

## 3. Customer contract: status and rejection reason

`GET /api/customers/me/contracts/{contractId}` (Customer) has a **new** field `managerReview`:

```json
"managerReview": { "status": "RETURNED", "rejectionReason": "…", "decidedAt": "…", "round": 2 }
```

- `status` is `PENDING_REVIEW`, `RETURNED` or `APPROVED`.
- `rejectionReason` is present only while RETURNED, and is customer-facing.
- The field is null for contracts without the review lifecycle.

Show "Hợp đồng chưa được phê duyệt" with the reason. No payment is possible for a rejected revision.

## 4. Customer survey result

`GET /api/customers/me/survey-requests/{surveyRequestId}` has a **new** field `surveyResult`, null until the survey is completed:

```json
"surveyResult": {
  "result": "NOT_FEASIBLE", "resultLabel": "Không đủ điều kiện lắp đặt",
  "failedCriteria": [ { "criterion": "structuralSuitability", "label": "Kết cấu mái" } ],
  "explanation": "…the technician's reason…", "completedAt": "2026-…+07:00", "version": 1 }
```

- `explanation` is filled only for NOT_FEASIBLE, and is never an internal note.
- Notification: `SURVEY_NOT_FEASIBLE` (in-app and SignalR), once per failed result.

## 5. Contract content and PDF

- **Contract text:** new contracts and drafts finalized from now on use the new payment-clause wording (§7). Signed contracts keep exactly what was signed.
- **PDF:** the final PDF (`…/signing/final-document`) is renderer v3:
  - customer name and "Số định danh cá nhân/CCCD" appear in section 1;
  - each device shows "Chính sách bảo hành" and "Chính sách đổi mới miễn phí" separately;
  - no policy version, policy source, template id or enum code is printed.
- **Remove from Web screens:**
  - any "Phiên bản chính sách" / "Nguồn chính sách" / "Nguồn điều khoản" display in **customer** views (`features/warranty/PolicyTerms.tsx` prints `sourceReference` as "Nguồn điều khoản"; keep it only in Admin policy screens);
  - any copy about paying before the paper contract, Sales reviewing cash receipts, or technicians not confirming cash.

## 6. Warranty schedule display (Manager and Customer)

`GET /api/contracts/{id}/warranty-schedule` (staff) and `GET /api/customers/me/contracts/{id}/warranty-schedule` (customer): unchanged shape. Per item:

| Field | How to show it |
|---|---|
| `durationMonths`, `startRule`, `coveredFaults`, `remedyScope`, `conditions`, `excludedFaults` + `exclusions`, `requiredEvidence` | "Chính sách bảo hành" |
| `replacementTermsModel = INDEPENDENT` with `replacementDurationMonths` | "Chính sách đổi mới miễn phí": **N tháng tính từ thời điểm bắt đầu bảo hành**, with `replacementEligibleFaults`, `replacementConditions`, `replacementExclusions` |
| `INDEPENDENT` with `replacementDurationMonths = null` | "Không áp dụng" (no free replacement agreed) |
| `LEGACY_REMEDY_SCOPE` | No replacement period. Replacement only through the remedy scope ("Thay thế") of the warranty. Never invent a period |

Never infer free replacement from the warranty period, a failed repair or the catalog.

## 7. Admin warranty policy configuration

Unchanged routes: `GET/POST/PUT /api/admin/warranty/policies…` and `POST /api/manager/warranty/policies/{id}/activate`.
- New policy versions are INDEPENDENT: set `replacementDurationMonths` (or leave it null for no free replacement), `replacementConditions`, `replacementExclusions`, and mark replacement-eligible covered faults.
- A contract copies the policy at finalization. Editing a policy never changes a finalized or signed contract.

## 8. Payment wording the screens must match

- **Deposit (30 %):** after the customer signs and the authorized Manager countersigns.
- **Cash:** PayOS QR, or cash confirmed on SmartSolar by the assigned technician.
- **Installation:** starts after the deposit is confirmed and the survey is FEASIBLE.
- **Balance (70 %):** due within 72 h after the customer's acceptance; a later payment is recorded as late.

## 9. Warranty extension: single panel and renewal (backend 2026-12-13, after `deb4f30`)

**Restore the renewal action only on a backend that includes this change.** Before it, every request with `warrantyExtensionPackageId` + `renewsSubscriptionId` was refused.

**Eligibility:** `GET /api/customers/me/after-sales/contracts/{contractId}/panel-coverage` (Customer).
- In `kinds[]`, the `WARRANTY_EXTENSION` entry's `renewableSubscriptionIds` now lists the extension terms that can be renewed: in force (PAID / ACTIVE), not ended, not already renewed, and their one panel still an active serialised panel.
- Show "Gia hạn" only for these ids.

**Order:** `POST /api/customers/me/after-sales/purchases` (Customer). Same endpoint as a new purchase.

```json
{ "contractId": "…", "warrantyExtensionPackageId": "…", "renewsSubscriptionId": "<the extension term to renew>",
  "includeContract": false, "paymentMethod": "ONLINE" }
```

Rules:
- `targetAssets` may be omitted: the panel is the renewed term's panel. If sent, it must be exactly that panel with `units: 1`.
- `quantity` must be 1 if sent.
- No `includeContract`, no `disasterPackageId`.

**Never** drop `renewsSubscriptionId` to turn a refused renewal into a new purchase. A new order for a panel whose manufacturer warranty has ended is refused anyway (`AFTER_SALES_INVALID_STATE`).

**Single panel (new order or renewal):**
- exactly one panel and one unit (`targetAssets: [{ assetId, units: 1 }]`);
- several panels, `units: 2`, a lot row, or the default "every eligible panel" → 400 `SERVICE_PANEL_SELECTION_VALIDATION_FAILED`;
- one order per panel.

**Dates:**

| Order | Starts | Ends |
|---|---|---|
| New order | When the panel's manufacturer warranty ends | Start + 6 / 12 / 24 months |
| Renewal | Exactly at the renewed term's end (continuous, no overlap, no new waiting rule) | That end + package months |

- The renewal keeps `renewsSubscriptionId` (the link to the renewed term).
- A renewal paid only after the renewed term already ended starts when it is paid: there is never retroactive cover.
- The response is `{ checkout, subscriptionIds }`; the subscription is AWAITING_PAYMENT until paid, then PAID (and ACTIVE from its start).

| Error code | Status | When |
|---|---|---|
| `SERVICE_SUBSCRIPTION_NOT_FOUND` | 404 | Unknown term, or a term of another contract / customer |
| `AFTER_SALES_INVALID_STATE` | 409 | Term of another kind or scope, term not in force, **exactly at or after its end**; a paid 30/70 contract sent with `includeContract` |
| `SERVICE_PANEL_SELECTION_VALIDATION_FAILED` | 400 | Another panel than the renewed one, more than one panel or unit |
| `SERVICE_SUBSCRIPTION_OVERLAP` | 409 | The term is already renewed (open checkout or paid renewal) |
| `AFTER_SALES_VALIDATION_FAILED` | 400 | Combined with a disaster package |

**UI:**
- On each extension term with a renewable id, show "Gia hạn bảo hành mở rộng", with the panel (serial), the new period (from the current end) and the price.
- Do not offer it after the end date.
- Never offer a multi-panel extension.
