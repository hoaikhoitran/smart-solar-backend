# SmartSolar — Paid replacement as a new contract, package disclosure for off-site equipment, customer-facing contract PDF

FE / Mobile handoff (backend branch `feat/warranty-extension`, working tree after `45e0452`; migration `20261212150027_ReplacementPurchaseAndPackageDisclosure`).
Everything below is implemented in the backend; **NEW** / **CHANGED** mark what earlier handoffs do not cover.

- Envelope, HTTP mapping and JSON conventions are unchanged:
  - Envelope: `{ isSuccess, traceId, data, error: { code, message, details, fieldErrors } }`.
  - HTTP status: `*_NOT_FOUND` → 404, codes containing `VALIDATION` → 400, `FORBIDDEN` → 403, other business codes → 409, retired route → 410
    `ENDPOINT_RETIRED`.
  - JSON: camelCase keys, UPPERCASE enum values, ISO-8601 instants (views use the company's local offset).
- Realtime is unchanged: SignalR method `realtime`, an invalidation envelope `{ version, eventId, eventType: "NotificationCreated", source, notificationType,
  resourceType, resourceId, occurredAt }`. This change adds **no new notification type**.

---

## 1. Paid replacement purchase (Web: Manager/Admin read-only · Mobile: Technician, Customer)

### 1.1 Business flow
Example: Contract A has 70 panels. One panel is collected and cannot be repaired.

1. Existing off-site flow:
   - The Manager records `NOT_REPAIRED`.
   - The Manager authorizes the unrepaired return (`POST /api/manager/after-sales/pickup-items/{id}/unrepaired-return`).
   - The customer books the return.
   - The technician starts the return visit.
2. At the return visit the technician explains the outcome and offers a new panel.
   - **Customer declines:** the technician verifies the hand-back (`…/pickup-items/{id}/return`) and the customer confirms receipt. The request closes as
     today (`NOT_COMPLETED` / `RETURNED_UNREPAIRED` when nothing else was repaired). No quotation, contract or payment is created.
   - **Customer agrees to buy:** the technician opens the purchase (**NEW** endpoint, 1.2). It is a **new installation contract (Contract B)** that runs
     through the existing Flow 2.
3. Flow 2, unchanged endpoints:

| Step | Who | Endpoint |
|---|---|---|
| On-site survey (three criteria, ROOF photo, bill of materials; nothing is copied from the old survey) | Technician | `POST /api/technicians/me/appointments/{appointmentId}/onsite-survey/start` → `PUT …/onsite-survey` (+ `POST …/attachments`) → `POST …/onsite-survey/complete` |
| Quotation cart (only for a FEASIBLE survey) | Technician | `POST /api/technician/survey-requests/{surveyRequestId}/quotation` → `POST /api/technician/quotations/{id}/lines` → `POST /api/technician/quotations/{id}/issue` |
| Customer agrees on site → **Contract B is created** (draft, 30/70) | Technician records it | `POST /api/technician/quotations/{id}/on-site-decision` `{ "decision": "AGREED", "expectedRevision": n, "note": null }` |
| Contract particulars, finalization | Technician | `PUT /api/technician/contracts/{contractId}/technical-review/supplement`, `POST /api/technician/contracts/{contractId}/technical-review/submit` |
| Customer signs | Customer | `GET` / `POST /api/customers/me/contracts/{contractId}/signing[/sign]` |
| Manager countersigns or rejects with a reason | Manager | `POST /api/contracts/{contractId}/signing/company-sign` · `POST /api/contracts/{contractId}/signing/reject` |
| 30% deposit (PayOS or technician cash) — only after both signatures | Customer / Technician | `POST /api/customers/me/contracts/{contractId}/installments/1/payment` · `POST /api/technician/contracts/{contractId}/installments/1/payment/cash/confirm` |
| Installation scheduling, equipment + serial registration, completion report, customer acceptance | existing | existing installation endpoints |
| 70% balance within 72 h of acceptance | Customer / Technician | `…/installments/2/payment` (same endpoints) |

Ownership:
- **Contract A** keeps its quantity (70), signed content, warranty snapshot and payments. The damaged panel stays on Contract A, ACTIVE with
  `nonOperationalSince` set (excluded from package sales). It is never moved.
- **Contract B** has its own quotation, contract number, 30/70 plan, warranty snapshot, installation, acceptance and payment history. The new panel is
  registered on Contract B's installation.

Free warranty replacement is **unchanged** (section 2): no contract, quotation or payment.

### 1.2 NEW — open the purchase from the return visit (Mobile, Technician)
`POST /api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase` — no body.
- Role: TECHNICIAN.
- Preconditions:
  - The visit is your accepted, IN_PROGRESS repair / rework visit of the request.
  - The pickup item belongs to that request (acknowledged receipt), with outcome `NOT_REPAIRED`, an unrepaired return authorized, no replacement approved,
    and status `UNDER_REPAIR` (being returned) or `RETURNED`.

Authorization (verified on a local run): no token → 401 `AUTH_UNAUTHORIZED`; another role → 403 `AUTH_FORBIDDEN`; a visit that is not yours → 404.

**Response 200** (`ApiResponse<ReplacementPurchaseView>`):
```json
{ "surveyRequestId": "…", "appointmentId": "…", "created": true, "originServiceRequestId": "…", "originPickupItemId": "…",
  "originalAssetId": "…", "originalSerialNumber": "JA2026X01", "originalContractId": "…", "propertySiteId": "…" }
```
- Creates a survey request with source `REPLACEMENT_PURCHASE`, status `Scheduled`, linked to the original request and pickup item.
- Also creates a survey appointment `ACCEPTED` for you, from now for 60 minutes. Use `appointmentId` with the on-site survey endpoints and
  `surveyRequestId` with the quotation cart.

**Idempotent:** while a purchase of this device is open, the same ids come back with `created: false`. A concurrent second call also returns the first
purchase. After the customer declines or withdraws (request Closed / Cancelled), a new purchase can be opened.

| HTTP | Code | When |
|---|---|---|
| 404 | `SERVICE_VISIT_NOT_FOUND` / `EQUIPMENT_PICKUP_ITEM_NOT_FOUND` | Not your visit / not this request's device |
| 409 | `AFTER_SALES_INVALID_STATE` | Visit not started, wrong purpose, or the device is not an unrepaired return |
| 409 | `AFTER_SALES_REPLACEMENT_PURCHASE_EXISTS` | The device's replacement was already agreed and paid in the retired chargeable flow |
| 409 | `AFTER_SALES_TECHNICIAN_UNAVAILABLE` | You have another survey appointment in this hour |

### 1.3 Traceability (Web + Mobile, read)
`PickupItemView` (all pickup-receipt reads, staff and customer) has a **NEW** field `replacementPurchase` (the latest purchase of that device, or null):
```json
"replacementPurchase": { "surveyRequestId": "…", "pickupItemId": "…", "serviceRequestId": "…", "surveyRequestStatus": "Scheduled", "appointmentId": "…",
  "appointmentTechnicianUserId": "…", "appointmentStatus": "ACCEPTED", "quotationId": "…", "quotationStatus": "ISSUED", "contractId": "…",
  "contractNumber": "HD-20261213-AB12CD", "contractStatus": "DRAFT", "openedAt": "…" }
```
- Fields not reached yet are null.
- The chain from Contract B back to Contract A is: contract → quotation → survey request (origin pickup item → asset → Contract A). Existing contract,
  quotation and survey views are unchanged.
- The after-sales history records `REPLACEMENT_PURCHASE_STARTED` on the request and on the original asset.

### 1.4 Duplicate prevention
| Duplicate | Prevented by |
|---|---|
| Second purchase of the same device | One open purchase per device (unique index); the endpoint is idempotent |
| Second quotation draft | One draft per survey request (existing) |
| Second contract | A retried AGREED returns the same contract (existing) |
| Second payment | One live / settled payment per installment (existing) |
| Duplicate serial | Serial unique per manufacturer (existing) |
| Original and replacement both counted as operational | The original stays non-operational on Contract A; the new panel is on Contract B |
| Selling a free warranty replacement | Refused (only unrepaired returns can be bought) |

### 1.5 CHANGED — retired chargeable replacement proposal (Web, Manager)
`POST /api/manager/after-sales/pickup-items/{pickupItemId}/chargeable-replacement` → **410** `ENDPOINT_RETIRED`, with
`details.replacement = "Technician: POST /api/technicians/me/after-sales/visits/{visitId}/pickup-items/{pickupItemId}/replacement-purchase"`.
Remove this action from the Manager UI.

Historical proposals are unaffected:
- Existing proposal items keep their after-sales quotation and payment.
- A paid one is still completed with `POST /api/manager/after-sales/pickup-items/{id}/replacement` (`PURCHASED`).
- Nothing already paid is converted.

Ordinary paid repairs, custom repair parts and labor, and on-site chargeable replacements in a repair quotation are unchanged.

## 2. Free warranty replacement — unchanged
Nothing in this release changes it:
- Eligibility (`LEGACY_REMEDY_SCOPE` / `INDEPENDENT`), the Manager's fact confirmations, the Manager's approval with the new serial and evidence, and the
  technician's serial verification.
- The new device is registered as `PENDING_ACCEPTANCE` → `ACTIVE`; the original becomes `REPLACED` at the customer's acceptance.
- The replacement stays on the original contract and keeps the original warranty start and end, the replacement period, the snapshot and the lineage.
- No quotation, contract or payment. Package allocations follow the existing transfer on acceptance; no new insurance mechanism was added.

## 3. Service packages for equipment temporarily off site (Web: Customer portal if any · Mobile: Customer, Technician)

### 3.1 Eligibility
| Equipment state | New package purchase |
|---|---|
| Active, operational | Eligible (normal rules) |
| Collected, pickup awaiting the customer's acknowledgement | Eligible **with disclosure + acknowledgement** |
| Off site, no outcome yet (workshop / manufacturer / service center) | Eligible **with disclosure + acknowledgement** |
| Repaired, awaiting return | Eligible **with disclosure + acknowledgement** (status `REPAIRED_AWAITING_RETURN`) |
| Repaired and reinstalled | Eligible (normal) |
| Final outcome `NOT_REPAIRED` (still off site) | **Ineligible** (`excludedPanels[].reason = "NOT_REPAIRED"`) |
| Replacement approved (`REPLACED_BY_MANUFACTURER`) | **Ineligible** (`REPLACEMENT_APPROVED`) |
| Returned unrepaired (`nonOperationalSince`) | Ineligible (`NON_OPERATIONAL`) |
| Replaced original / new device pending acceptance | Ineligible (`REPLACED` / `PENDING_ACCEPTANCE`) |
| Accepted purchased replacement (Contract B) | Eligible under Contract B (separate purchase) |
| Accepted free warranty replacement | Unchanged behaviour |

All other package rules are unchanged:
- ownership, contract eligibility, package compatibility, the warranty-extension warranty requirement;
- overlap, whole-lot rule, waiting periods and effective dates;
- server-side pricing (unit price × units), PayOS, technician cash.

**Default quantity** now includes temporarily off-site eligible panels.

### 3.2 CHANGED — `GET /api/customers/me/after-sales/contracts/{contractId}/panel-coverage` (and the technician's `GET /api/technicians/me/after-sales/projects/{projectId}/panel-coverage`)
Each `panels[]` item has a **NEW** field `offSite` (null when on site):
```json
"offSite": { "assetId": "…", "productName": "Tấm pin JA Solar 550W", "manufacturer": "JA Solar", "model": "JAM72S30", "serialNumber": "JA2026X01",
  "contractNumber": "HD-20261201-XYZ123", "receiptNumber": "PR-20261210-ABC", "collectedAt": "2026-12-10T09:00:00+07:00",
  "destinationType": "MANUFACTURER", "destinationName": "JA Solar Service HCM", "repairStatus": "UNDER_REPAIR", "latestOutcome": null,
  "expectedReturnAt": null, "resultUnknown": true,
  "message": "Thiết bị Tấm pin JA Solar 550W, số serial JA2026X01, đã được SmartSolar tiếp nhận để kiểm tra và sửa chữa vào ngày 10/12/2026. Hiện tại, chưa có kết luận cuối cùng về khả năng sửa chữa hoặc thay thế thiết bị. Quý khách vẫn có thể lựa chọn mua gói dịch vụ cho thiết bị này. Tuy nhiên, gói dịch vụ không áp dụng hồi tố đối với hư hỏng đã phát sinh trước thời điểm gói có hiệu lực. Quyền lợi được thực hiện theo điều khoản của gói dịch vụ đã mua." }
```
- `repairStatus`: `AWAITING_PICKUP_ACKNOWLEDGEMENT` | `UNDER_REPAIR` | `REPAIRED_AWAITING_RETURN`.
- `latestOutcome`: null | `REPAIRED`.
- `expectedReturnAt`: only when recorded; never estimated.
- Show `message` as the warning. It already uses the recorded result when there is one.
- `excludedPanels[].reason` gains `NOT_REPAIRED` and `REPLACEMENT_APPROVED`.

### 3.3 NEW — disclosure preview (Customer)
`POST /api/customers/me/after-sales/contracts/{contractId}/package-disclosures` — role CUSTOMER (own contract; a technician token gets 403).
Response type: `ApiResponse<PackageDisclosureView>`.

Request: `{ "assetIds": ["…", "…"] }` (null / empty = every operational panel).

Response 200:
```json
{ "contractId": "…", "contractNumber": "HD-…", "devices": [ { …OffSiteDisclosure as above… } ], "version": "OFFSITE_PACKAGE_DISCLOSURE_V1",
  "disclosureToken": "64-hex", "acknowledgementStatement": "Tôi đã đọc, hiểu tình trạng hiện tại của thiết bị và các rủi ro được thông báo. Tôi đồng ý tiếp tục mua gói dịch vụ cho các thiết bị đã chọn.",
  "acknowledgementRequired": true }
```
- Only the selected panels that are off site are listed. With none off site: `devices: []`, `disclosureToken: null`, `acknowledgementRequired: false`.
- `disclosureToken` is the SHA-256 of exactly what is shown. Any change to a device's state, outcome, expected return or the selection gives a new token.

| HTTP | Code | When |
|---|---|---|
| 404 | `AFTER_SALES_PROJECT_NOT_FOUND` | Not your contract |
| 400 | `SERVICE_PANEL_SELECTION_VALIDATION_FAILED` | A non-operational or foreign panel, or a final-outcome device (`details.assetId`) |

### 3.4 NEW — customer acknowledgement (Customer)
`POST /api/customers/me/after-sales/contracts/{contractId}/package-disclosures/acknowledgements` → **201** (`ApiResponse<PackageDisclosureAcknowledgementView>`)

Role CUSTOMER only: another role → 403; another customer's contract → 404 `AFTER_SALES_PROJECT_NOT_FOUND`.

Request: `{ "assetIds": ["…"], "disclosureToken": "64-hex", "acknowledged": true }`

Response:
```json
{ "acknowledgementId": "…", "contractId": "…", "assetIds": ["…"], "disclosureToken": "64-hex", "acknowledgedAt": "…", "expiresAt": "…", "consumed": false }
```
- The acknowledgement checkbox **must not be preselected**. `acknowledged: false` → 400 `AFTER_SALES_VALIDATION_FAILED` (`fieldErrors.acknowledged`).
- Stale token → 409 `SERVICE_PACKAGE_DISCLOSURE_CHANGED` (`details` = the fresh disclosure). Show it again.
- Nothing off site → 400 (`fieldErrors.assetIds`).
- Stored with the customer's identity, time, statement, version, token and an immutable snapshot of the disclosed devices (pickup receipt, status, outcome).
- **Single use:** consumed by the first package order of exactly this selection within **24 h**.

### 3.5 CHANGED — purchase (Customer) and technician-assisted order
`POST /api/customers/me/after-sales/purchases` — **NEW** optional fields:
```json
{ "contractId": "…", "disasterPackageId": "…", "includeContract": false, "paymentMethod": "ONLINE",
  "quantity": 70, "targetAssets": null,
  "offSiteDisclosureToken": "64-hex", "offSiteDisclosureAcknowledged": true }
```
- With off-site panels in the selection (the default selection included), the order needs one of:
  - `offSiteDisclosureAcknowledged: true` with the current token (the customer ticked it in this purchase); or
  - an unused acknowledgement of the same selection from 3.4.
- Panels the customer excluded through `targetAssets` / a lower quantity need no acknowledgement. Example: 69 healthy panels selected, the off-site one
  left out.

`POST /api/technicians/me/after-sales/projects/{projectId}/package-orders`:
- Body unchanged. A technician **cannot acknowledge**.
- If the selection contains off-site panels: the customer acknowledges in the customer app (3.3 → 3.4), then the technician retries. The backend uses the
  customer's matching, unused, unexpired acknowledgement.
- Payment alone is never treated as acknowledgement.

Errors (both endpoints):

| HTTP | Code | `details` | Action |
|---|---|---|---|
| 409 | `SERVICE_PACKAGE_DISCLOSURE_ACKNOWLEDGEMENT_REQUIRED` | The disclosure (3.3 shape) | Show the disclosure; the customer acknowledges |
| 409 | `SERVICE_PACKAGE_DISCLOSURE_CHANGED` | The fresh disclosure | The state or selection changed (also re-checked under the contract lock just before the payment attempt), or the acknowledgement was already used: acknowledge again |
| 400 | `SERVICE_PANEL_SELECTION_VALIDATION_FAILED` | | Ineligible panel (final outcome, non-operational…), lot rules, quantity rules (unchanged) |

Once a payment attempt exists, its quantity, amount and covered devices never change. No refunds.

Single use and concurrency: the acknowledgement is consumed inside the contract row lock, in the same transaction that creates the payment attempt (and
records that attempt on it). A concurrent second order with the same acknowledgement waits, then sees it consumed or expired, and gets
`SERVICE_PACKAGE_DISCLOSURE_CHANGED`. Repeated acknowledgement calls create separate single-use rows, which expire unused. Both purchase endpoints answer
**201** with `ApiResponse<PurchaseView>`.

### 3.6 Permanent failure and existing subscriptions
- A panel returned unrepaired (final outcome) stays on its contract, with its history and contracted quantity, and is excluded from future purchases.
- Existing subscriptions keep their purchased quantity, amount, dates, allocations and valid claims. Nothing is cancelled, rewritten, refunded, suspended or
  transferred.
- Contracts A and B are bought separately (contract-specific purchases): for example 69 eligible units on A and 1 on B. Nothing moves automatically from A
  to B.
- No retroactive coverage: claims still check the incident time against the package's effective date, waiting period and exclusions (unchanged).

## 4. Contract documents (Web + Mobile: signing screens, PDF viewer)

### 4.1 Payment wording (CHANGED for new content)
- Generated clauses for new contracts:
  - Heading `ĐIỀU KHOẢN THANH TOÁN` (no technical version).
  - Deposit "thanh toán sau khi khách hàng và đại diện SmartSolar ký hợp đồng".
  - Balance "trong vòng {72} giờ kể từ khi khách hàng nghiệm thu công trình trên hệ thống".
  - Item 4 states payment by PayOS QR, or cash paid directly to the installation's SmartSolar technician and confirmed in the system (V4).
  - Amounts in Vietnamese format (`45.714.000`).
- **Unsigned drafts** with the old wording are corrected automatically when the technician finalizes them (again)
  (`POST /api/technician/contracts/{id}/technical-review/submit`). Event `PAYMENT_CLAUSES_CORRECTED`.
- **Customer-signed (awaiting Manager), signed or paid contracts are never changed.** To correct one awaiting the Manager, use the existing Manager
  rejection; the technician then finalizes again.
- Signing content (`GET …/signing`, `content.paymentObligations[]`) has two **NEW** fields for content built from now on:
  - `dueRule`: `AFTER_BOTH_SIGNATURES` | `WITHIN_HOURS_AFTER_ACCEPTANCE`.
  - `dueText` (Vietnamese): "Sau khi khách hàng và đại diện SmartSolar ký hợp đồng" / "Trong vòng 72 giờ kể từ khi khách hàng nghiệm thu công trình".

  Show `dueText`. Content frozen earlier has neither field: show "Theo các điều khoản thanh toán trong phần điều khoản hợp đồng đã ký" (no section number:
  the signed clauses are part of the contract terms of that document).
- Payment state transitions are unchanged.

### 4.2 PDF (renderer `contract-pdf-v2`)
- Headings and labels are Vietnamese. Payment heading `4. Điều khoản thanh toán`, with 30% / 70% shown in the table.
- Survey criteria and conclusion are shown in Vietnamese (Đạt / Không đạt, Đủ / Không đủ điều kiện lắp đặt).
- Warranty blocks show product, manufacturer, model, device type, warranty type, provider, duration, start ("Kể từ ngày …"), policy version
  ("Phiên bản n"), policy source (shown as written, including any test-data disclaimer), faults by name, remedies in Vietnamese and free-replacement terms.
- No policy keys, UUIDs or raw enums.
- Signatures: two columns, **ĐẠI DIỆN SMARTSOLAR** (name, title, image, date) and **KHÁCH HÀNG** (name, image, date), kept on one page, plus one plain
  sentence (in-app handwritten signatures, not a certified digital signature).
- Footer: `Hợp đồng {số hợp đồng} | Trang x/y`.
- Pagination:
  - headings never stay alone at the bottom of a page;
  - the payment table and short tables (≤ 12 rows) stay on one page; longer warranty tables may continue on the next page instead of leaving blank space;
  - the signature section (heading, both columns, signing-method sentence) is never split;
  - signature images are 1.8 cm high with their own aspect ratio, fitted to the column width when very wide, never stretched.
- No hashes, approval revisions or signing sessions are printed anywhere.
- Unchanged:
  - Integrity: document SHA-256, signature-image SHA-256, frozen snapshots, approval revision, signing session, package hashes and the PDF hash.
  - Existing finalized PDFs are not regenerated.
  - The signing disclaimer and acceptance statement version in the signing content (`CONTRACT-SIGNING-V3-2026-12-11`), so in-flight signing is
    unaffected.
- Supplemented particulars (`PUT /api/technician/contracts/{id}/technical-review/supplement`, free keys): printed under "Thông tin bổ sung" with Vietnamese
  labels for the snapshot fields (`customerName`, `customerPhone`, `customerEmail`, `propertyName`, `province`, `district`, `streetLine`), representative
  and identity fields (`representativeName`, `representativeTitle`, `identityDocumentNumber`, `idNumber` / `citizenId`, `identityIssuedAt`,
  `identityIssuedBy`, `passportNumber`, `dateOfBirth`, `permanentAddress`, `taxCode`, `companyName`, `businessRegistrationNumber`), and contact / bank /
  invoice fields. Keys match without case, `_` or `-`. A key with no defined label is printed as **"Thông tin bổ sung khác"** with its value as entered.
  Prefer the listed keys.
- Closed code lists with no label print "Không xác định"; free text (roof type / material typed by the technician, catalog units) prints as entered.
- Presentation mappings (FE may reuse them for its own screens): see `src/SmartSolar.Modules/CustomerContracts/ContractPresentation.cs`, for example:
  - `CUSTOMER` → Khách hàng, `COMPANY` → Đại diện SmartSolar;
  - `MANUFACTURER_ACTIVATION` → Kể từ ngày kích hoạt bảo hành của nhà sản xuất, `INSTALLATION_ACCEPTANCE` → Kể từ ngày nghiệm thu lắp đặt;
  - `REPAIR` → Sửa chữa, `REPLACEMENT` → Thay thế, `PARTS` → Linh kiện, vật tư, `LABOR` → Nhân công, `TRANSPORT` → Vận chuyển;
  - `COVERED` → Thuộc phạm vi bảo hành, `EXCLUDED` → Không thuộc phạm vi bảo hành;
  - `CASH` → Tiền mặt, `ONLINE` → Thanh toán trực tuyến;
  - `SOLAR_PANEL` → Tấm pin năng lượng mặt trời, `INVERTER` → Bộ biến tần, `BATTERY` → Pin lưu trữ điện;
  - `FEASIBLE` → Đủ điều kiện lắp đặt, `NOT_FEASIBLE` → Không đủ điều kiện lắp đặt.

  API values are unchanged.

## 5. Implementation checklist
**Mobile — Technician**
- On a return visit whose device is an unrepaired return, add the action "Khách mua thiết bị thay thế" → 1.2.
- Then continue the existing survey → quotation → on-site decision → contract screens with the returned ids.
- Package orders: handle 409 `…ACKNOWLEDGEMENT_REQUIRED` by asking the customer to confirm in their app, then retry.

**Mobile / Web — Customer**
- Panel coverage: show `offSite.message` per panel.
- Before buying a selection with off-site panels, show the 3.3 disclosure with an unticked checkbox, then send `offSiteDisclosureAcknowledged: true` and the
  token (or use 3.4).
- Handle `…DISCLOSURE_CHANGED` by showing the new disclosure.
- Contract screens: show `paymentObligations[].dueText`.
- Pickup receipts: show `replacementPurchase.contractNumber` when present.

**Web — Manager / Admin**
- Remove the "chargeable replacement" action (410).
- Pickup item detail: show the `replacementPurchase` link to Contract B.
- Contract review: nothing new; finalizing an old draft corrects its wording automatically.
