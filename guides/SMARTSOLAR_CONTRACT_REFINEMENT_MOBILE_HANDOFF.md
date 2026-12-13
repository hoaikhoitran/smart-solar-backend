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
  - `replacementTermsModel === 'INDEPENDENT'` with `replacementDurationMonths` → "**02 tháng kể từ ngày nghiệm thu công trình**" (period + start rule, §11.2), plus `replacementEligibleFaults` (names), `replacementConditions` and `replacementExclusions`;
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
- Balance (70 %): contract text "thanh toán sau khi khách hàng nghiệm thu công trình" (no hour count, no late-payment sentence; §11.1). Operationally still due 72 h after acceptance.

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

## 10. Disaster protection: every eligible panel (backend 2026-12-13, after `96e3608`)

Customer endpoints as on Web (§10 there). Technician on behalf:
- eligibility: `GET /api/technicians/me/after-sales/projects/{projectId}/panel-coverage`;
- order: `POST /api/technicians/me/after-sales/projects/{projectId}/package-orders` with `{ "disasterPackageId": "…", "paymentMethod": "CASH" }` (no `targetAssets`, no `quantity`; a renewal adds `renewsSubscriptionId`).

Only a technician of that installation may order (otherwise 404 `AFTER_SALES_PROJECT_NOT_FOUND`).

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

**Mobile UI (customer and technician):**
- Disaster protection automatically covers every eligible panel. No per-panel checkbox, no editable quantity.
- Show N, the unit price and the total before confirmation.
- Keep the off-site disclosure and customer acknowledgement exactly as today (a 409 with a disclosure means: acknowledge first).
- Warranty extension still requires **selecting exactly one eligible panel**; several panels need separate orders (§9).

## 11. Final contract, warranty data and scheduling refinement (backend 2026-12-13, after `1f6e019`)

The row labels in §6 are superseded by §11.2 (five rows each).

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
