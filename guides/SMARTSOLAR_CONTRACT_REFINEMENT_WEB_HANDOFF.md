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
| `replacementTermsModel = INDEPENDENT` with `replacementDurationMonths` | "Chính sách đổi mới miễn phí": **"02 tháng kể từ ngày nghiệm thu công trình"** (period + start rule, §11.2), with `replacementEligibleFaults`, `replacementConditions`, `replacementExclusions` |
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
- **Balance (70 %):** contract text "thanh toán sau khi khách hàng nghiệm thu công trình" (no hour count, no late-payment sentence; §11.1). Operationally the installment is still due 72 h after acceptance.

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

## 10. Disaster protection: every eligible panel (backend 2026-12-13, after `96e3608`)

Customer endpoints: `GET /api/customers/me/after-sales/contracts/{contractId}/panel-coverage` and `POST /api/customers/me/after-sales/purchases`.

**Rule (owner decision, 2026-12-13):**
- Disaster protection (`DISASTER_PROTECTION`, priced `PER_PANEL`) always covers **every eligible panel** of the contract.
- There is no panel selection and no partial quantity, for the customer and the technician on behalf alike.
- The backend computes the set: active and operational panels of the handed-over installation, excluding replaced, pending-acceptance, confirmed-broken and finally-off-site panels.
- The amount is the package `price` × the eligible units; the server computes it.

**Eligibility (source of truth):** in the `DISASTER_PROTECTION` entry of `kinds[]`:

| Field | Meaning |
|---|---|
| `activePanelUnits` | Eligible units N |
| `heldUnits` | Units covered by another term |
| `availableUnits` | N when nothing is covered, otherwise 0 |
| `defaultQuantity` | = `availableUnits` |
| `selectionRequired` | Always **false** |
| `blocker` | Why it cannot be bought now |
| `renewableSubscriptionIds` | Terms that can be renewed |

`blocker` values:
- an installation-wide term is in force;
- the bundled package is not provisioned yet;
- **more eligible panels than the contract states** (staff must reconcile);
- **the contract is partly covered by another disaster term** (historical data: the contract is covered as a whole when that term ends, or by renewing it).

`perPanelPackages[]` gives the package `price` (unit price).

**Order (new purchase):**

```json
{ "contractId": "…", "disasterPackageId": "…", "includeContract": false, "paymentMethod": "ONLINE" }
```

- Omit `targetAssets` and `quantity`.
- If sent, `targetAssets` must list **exactly** every eligible panel row with its full units, and `quantity` must equal N. Otherwise the request is refused.
- Never split disaster protection into partial orders. Never remove `renewsSubscriptionId` from a renewal to retry it as a new purchase.

**Renewal:** `{ "contractId": "…", "disasterPackageId": "…", "renewsSubscriptionId": "<term in force>", "includeContract": false }`.
- It covers the **complete current eligible set** (for example a replacement panel the old term never covered), starting exactly when the renewed term ends.
- There is no new waiting period, and the link to the renewed term is kept.
- Refused when the term is not in force (exactly at or after its end), or when it is already renewed.

**Response:** `{ checkout, subscriptionIds }`.
- The subscription has `coveredUnits` = N, `unitPrice`, `price` = unit price × N, status AWAITING_PAYMENT.
- After payment it is PAID (ACTIVE from its start; a new term starts after the waiting period).
- The eligible set is re-checked under the contract lock when the checkout is created and again when the payment settles. If panels changed in between, the checkout is refused, or the paid line is kept for review (REVIEW_REQUIRED, unapplied money): partial cover is never granted.

| Error code | Status | When |
|---|---|---|
| `SERVICE_PANEL_SELECTION_VALIDATION_FAILED` | 400 | `targetAssets` not exactly the eligible set (partial, part of a lot, duplicate row, foreign or ineligible panel); `quantity` ≠ N; no eligible panel (`details.eligibleUnits: 0`); every panel already covered (`details.availableUnits: 0`) |
| `AFTER_SALES_INVALID_STATE` | 409 | Contract panel quantity unknown; more eligible panels than contracted (reconcile); renewal of a term not in force, or of another kind |
| `SERVICE_SUBSCRIPTION_OVERLAP` | 409 | Contract partly covered by another disaster term; term already renewed; eligible panels changed when the checkout was created |
| `SERVICE_SUBSCRIPTION_NOT_FOUND` | 404 | Unknown term, or a term of another contract |
| `SERVICE_PACKAGE_PRICING_UNIT_VALIDATION_FAILED` | 400 | Installation-wide (legacy) disaster package |

**Web customer UI:**
- Remove panel selection for disaster protection.
- Show the eligible panels as a **read-only** list.
- Show the eligible panel count N, the unit price and the total (unit price × N); the final amount is the checkout's `amount`.
- Disable the purchase when `availableUnits` is 0 or a `blocker` is present, and show the blocker text.
- Offer "Gia hạn" only for `renewableSubscriptionIds`.
- The warranty-extension single-panel selection and renewal UI (§9) is unchanged.
- No technician screens on Web.

## 11. Final contract, warranty data and scheduling refinement (backend 2026-12-13, after `1f6e019`)

### 11.1 Contract wording (new and unsigned contracts only)

- Balance clause: **"Đợt 2 – 70% còn lại: [số tiền] VND, thanh toán sau khi khách hàng nghiệm thu công trình."**
  - No hour count and no late-payment sentence anywhere in the contract.
  - Signing content `paymentObligations[BALANCE].dueText` is now **"Sau khi khách hàng nghiệm thu công trình"**.
  - `dueRule` is unchanged (`WITHIN_HOURS_AFTER_ACCEPTANCE`): it names the operational rule, not contract text.
- Unsigned drafts carrying any older balance wording are corrected when the technician finalizes them. Signed and frozen content is never rewritten: those PDFs keep what was signed (including "Trong vòng 72 giờ…").
- **Unchanged operationally:**
  - the balance installment `dueAt` is still acceptance + 72 h;
  - overdue notices, payment records and the ledger are untouched.
  - Contract screens must not print "72 giờ" or "trễ hạn" as contract terms. Operational screens may keep showing the due date (pending owner confirmation, see §11.6).
- PDF:
  - the **"Thông tin bổ sung"** section is gone. It held the supplement rows, including the redundant "Người đại diện" table. The supplement stays in the signed content.
  - The parties (section 1), the authorized signatory (section 7) and both signature blocks are kept.
  - The signing-method paragraph ("chữ ký tay … không phải chữ ký số …") is no longer printed. Evidence, consent, document hash, revision checks and audit are unchanged and internal.
- Signatory title:
  - The PDF and the **customer** signing package (`signatures[].signatoryTitle`) show known English titles in Vietnamese: "Technical Manager" → **"Quản lý kỹ thuật"** (also Manager → Quản lý, Director → Giám đốc). Other titles are shown as entered.
  - Staff responses keep the stored title. Roles are not renamed.
- The signing package still returns `disclaimer` (and the consent `statement`, version `CONTRACT-SIGNING-V3-2026-12-11`, which the sign request must echo). Do not render `disclaimer` as a paragraph of the contract preview. Changing the consent text needs a new statement version coordinated with the apps: owner decision, not done.

### 11.2 Warranty and free replacement (same layout in the PDF and the screens)

Start-rule label `INSTALLATION_ACCEPTANCE` is now **"Kể từ ngày nghiệm thu công trình"**.

"Chính sách bảo hành" rows, in this order (names only, never codes, IDs, policy keys/versions or source references):
1. Thời hạn bảo hành: `durationMonths`, two digits (e.g. "120 tháng", "24 tháng").
2. Thời điểm bắt đầu: `startRule` label.
3. Hạng mục bảo hành: `coveredFaults[].name` joined by "; ", then "Phương thức khắc phục: …".
4. Điều kiện bảo hành: `conditions`, then "Hồ sơ cần có: `requiredEvidence`".
5. Trường hợp loại trừ: `excludedFaults[].name` and `exclusions`.

"Chính sách đổi mới miễn phí" (manufacturer lines only):

| Snapshot | Rows |
|---|---|
| `replacementTermsModel = INDEPENDENT`, `replacementDurationMonths = n` | Thời hạn đổi mới: **"{n:00} tháng " + start-rule label in lower case**, e.g. "02 tháng kể từ ngày nghiệm thu công trình". Hạng mục đổi mới: `replacementEligibleFaults[].name`. Điều kiện đổi mới: `replacementConditions`. Trường hợp loại trừ: `replacementExclusions` |
| `INDEPENDENT`, `replacementDurationMonths = null` | "Đổi mới miễn phí: Không áp dụng" |
| `LEGACY_REMEDY_SCOPE` | No period, ever. Replacement only through the remedy "Thay thế" of the warranty (historical meaning) |

Every value comes from the contract snapshot: never hard-code 2 months. The installation workmanship line has no free replacement.

### 11.3 Why TEST contracts show no free replacement, and how to prepare TEST data

- **Root cause: data, not code.** The TEST/production policies of TEST-PANEL-5K, TEST-INVERTER-5K and TEST-BATTERY-5K are versions created before 2026-12-12:
  - `replacementTermsModel = LEGACY_REMEDY_SCOPE`;
  - no replacement period;
  - zero replacement-eligible faults.
- A contract copies the ACTIVE version when its warranty schedule is built (draft/finalization). So contracts built from them correctly show no independent period.
- Verified path (unit test `ContractRefinementTests.Sample_PDFs_…`, through the production handlers):
  1. Admin creates a new version with `replacementDurationMonths: 2` and eligible faults;
  2. Manager activates it;
  3. a new unsigned contract is finalized;
  4. its snapshot carries 2 months, only the named faults are eligible, and the manufacturer duration is kept;
  5. it is signed and rendered.
- TEST procedure (API only; no SQL; activation needs owner approval): `scripts/test-data/warranty-replacement-test-policies.sh`.
  - Dry run by default; `--apply` creates DRAFT versions; `--activate` with a MANAGER token activates them.
  - It refuses to run unless `SMARTSOLAR_TARGET_ENV=TEST`.
  - Idempotent: reuses a matching draft and skips a matching active version.
  - Stops without changes if a product, active policy or fault code is missing, or if a named fault is not already COVERED.
  - Terms:
    - replacement period 2 months from the version's start rule (INSTALLATION_ACCEPTANCE);
    - eligible faults: PANEL_CELL_HOTSPOT | INVERTER_HARDWARE_ALARM, INVERTER_NO_OUTPUT | BATTERY_BMS_FAULT. Every other COVERED fault stays repair-only;
    - conditions: manufacturing defect confirmed, valid serial, sufficient evidence, replacement conditions satisfied;
    - exclusions: physical impact, natural disaster, flooding, lightning, unauthorized repair;
    - manufacturer durations and all other warranty terms are copied unchanged;
    - the installation workmanship policy is not touched.
- After activation, only contracts whose warranty schedule is built afterwards (new or returned-to-draft unsigned contracts) get the new terms. Signed contracts keep their snapshot.

### 11.4 Survey booking: no slot whose acceptance deadline has already passed

- **Root cause.** The acceptance deadline of a new open job is LEAST(booked + `acceptanceWindowMinutes`, start − `acceptanceMinimumLeadMinutes`). But availability and booking only applied `minimumBookingLeadMinutes`.
  - Example with the production settings (lead 121, window 240): at 07:59 the slots 08:00–10:00 were offered and accepted with deadlines already in the past. The job went straight to "needs staff" and could not be accepted.
  - The next day always worked because start − 121 min lay in the future.
- **Now:**
  - `GET …/survey-slots` lists only starts **strictly after now + max(minimumBookingLeadMinutes, acceptanceMinimumLeadMinutes)**;
  - booking and customer reschedule refuse other starts with **400 `INVALID_BOOKING_TIME`** ("…it must be more than N minutes from now…");
  - a Sales reschedule that names a technician keeps the booking lead only;
  - the deadline is re-checked at the moment of the reservation.
  - Example at 07:59 with lead 121: 10:00 (exactly now + 121) is not offered; 10:30 is offered with deadline 08:29.
  - Custom technician periods and next-day slots follow the same rule.
- Working hours, zones, leave, buffers, horizon and capacity checks are unchanged.
- **Screens:** show the returned slots as they are. On `INVALID_BOOKING_TIME`, reload the slots ("Khung giờ này không còn khả dụng, vui lòng chọn giờ khác"). Do not compute your own lead time.

### 11.5 Disaster protection renewal at expiration (1f6e019 kept)

- A per-panel term can be renewed only while it is in force: `renewsSubscriptionId` of a term at or after its `endsAt` → 409 `AFTER_SALES_INVALID_STATE`. Buy new coverage instead.
- A renewal bought in force and paid exactly at `endsAt` continues the term: same start, no waiting period, `renewsSubscriptionId` kept.
- If it is paid after `endsAt`, it starts at payment with the waiting period again and no renewal link.
- The full-contract rule is unchanged.

### 11.6 Decisions waiting for the owner

1. **Contract text vs operational deadline:** the contract says the balance is due "sau khi khách hàng nghiệm thu công trình", while the ledger still sets `dueAt` = acceptance + 72 h and sends overdue notices. Choose to keep the operational 72 h, or state it in the contract again.
2. **Consent statement / `disclaimer`:** the in-app consent statement still contains the handwritten-signature sentence (versioned and echoed by the apps). Removing it needs a new statement version released together with the apps.
3. **TEST policy activation:** run the script with `--apply --activate` only after approval.
