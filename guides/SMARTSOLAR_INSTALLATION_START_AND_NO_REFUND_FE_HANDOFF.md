# SmartSolar — Simplified Survey, Installation Start & No Refund — FE Handoff (Web + Mobile)

- **Backend:** branch `feat/warranty-extension`, on top of `41c6517` (2026-12-12).
- **Migration:** none for this step (schema unchanged). The retired data stays as history: survey `requiredPermits` / conditions confirmation, project safety check, installation checklist rows.
- **Replaces** the previous version of this file. Signing, 30/70, technician cash and no-refund rules are unchanged: see `SMARTSOLAR_CONTRACT_AND_CASH_PAYMENT_V4_FE_HANDOFF.md` and §6 below.
- **Conventions (unchanged):**
  - envelope `{ isSuccess, traceId, data, error: { code, message, details, fieldErrors } }`;
  - JSON camelCase;
  - `*_NOT_FOUND` → 404, `*VALIDATION*` → 400, `FORBIDDEN` / `AUTH_FORBIDDEN` → 403, retired route → 410 `ENDPOINT_RETIRED` (`details.replacement`), other business codes → 409.

---

## 1. What changed

| Before (`41c6517`) | Now |
|---|---|
| Survey: suitability `SUITABLE` / `SUITABLE_WITH_CONDITIONS` / `NOT_SUITABLE`; conclusion chosen by the technician, incl. `FEASIBLE_WITH_CONDITIONS` + a conditions confirmation | **3 checkboxes**: fire safety (PCCC), roof structure, electrical connection — each `SUITABLE` or `NOT_SUITABLE`. The backend **derives** the conclusion: all `SUITABLE` → `FEASIBLE`; any `NOT_SUITABLE` → `NOT_FEASIBLE` (reason required) |
| `requiredPermits`, `safetyRequirements`, `proposedInverterLocation` required at completion | Not required (`requiredPermits` removed from the API; the other two stay optional text) |
| Installation checklist of legal documents (EVN / PCCC / structural) blocking the start and the acceptance | **No checklist, no document gate** |
| Technician safety check (`safety-check`, `siteSafe` / `matchesSurvey`) before the start | **Removed**: the technician just presses Start |
| No Manager readiness approval | Unchanged (still none) |

Start is allowed when:
1. the survey is `FEASIBLE`;
2. the contract is signed by the customer and the Manager;
3. the 30 % deposit is paid;
4. the technician is assigned and has accepted;
5. the project is `SCHEDULED`.

---

## 2. Shared reference

### 2.1 Survey assessment

Request fields (`PUT /api/technicians/me/appointments/{appointmentId}/onsite-survey`, and `changes` of `POST …/onsite-survey/amendments`):

```json
{ "revision": 3, "roofType": "FLAT_CONCRETE", "roofMaterial": "CONCRETE", "roofLengthM": 12, "roofWidthM": 8, "usableAreaM2": 80,
  "tiltDegree": 10, "azimuthDegree": 180, "roofCondition": "GOOD", "electricalCabinetNotes": "Main cabinet 63A",
  "fireSafetySuitability": "SUITABLE", "structuralSuitability": "SUITABLE", "electricalSuitability": "NOT_SUITABLE",
  "feasibilityReasons": "Tủ điện không đủ tải, cần nâng cấp",
  "billOfMaterials": { "materials": [ { "productId": "…", "quantity": 10 } ], "serviceItems": [], "installationNotes": null } }
```

- The three criteria accept only `SUITABLE` or `NOT_SUITABLE`. `SUITABLE_WITH_CONDITIONS` → `400 VALIDATION_FAILED` (`fieldErrors.<criterion>`).
- `installationFeasibility` is computed by the backend.
  - Omit it, or send exactly the derived value.
  - Anything else (including `FEASIBLE_WITH_CONDITIONS`) → `400 VALIDATION_FAILED` (`fieldErrors.installationFeasibility`).
- `requiredPermits` no longer exists. `safetyRequirements`, `proposedInverterLocation` and `structuralAssessmentNotes` stay optional text.
- **Complete** (`POST …/onsite-survey/complete` `{ "revision": 4 }`) needs:
  - the three criteria;
  - `feasibilityReasons` when one criterion is `NOT_SUITABLE`;
  - the existing roof / cabinet fields and a `ROOF` photo.

  Missing fields → `409 ONSITE_SURVEY_INCOMPLETE` (`details` lists them).
- The survey view's `data.installationFeasibility` is `FEASIBLE`, `NOT_FEASIBLE`, or `null` while incomplete.
- Older reports can still show `FEASIBLE_WITH_CONDITIONS` / `SUITABLE_WITH_CONDITIONS` (history). They are **not** treated as feasible: the technician amends the survey (possible only before a contract exists).

UI:
- three checkboxes, "Đạt" = `SUITABLE` and "Không đạt" = `NOT_SUITABLE`;
- show the derived conclusion;
- show a required reason field when a box is "Không đạt".

### 2.2 Start conditions (`startConditions`)

Returned in the staff project view (`GET /api/installation-projects/{projectId}`) and the technician view (`GET /api/technicians/me/installation-projects/{projectId}`):

```json
"startConditions": { "contractReady": true, "surveyFeasible": true, "blockedReason": null }
```

| `blockedReason` | Meaning |
|---|---|
| `INSTALLATION_CONTRACT_NOT_PAID` | not signed by both parties, or the 30 % deposit is not paid |
| `INSTALLATION_SURVEY_NOT_VALID` | survey not `FEASIBLE` (or incomplete for contracts signed in the app) |
| `null` | no contract / survey obstacle |

The technician view also keeps `canStart` / `startBlockedReason`:
- `INSTALLATION_ASSIGNMENT_NOT_ACCEPTED`;
- `INSTALLATION_INVALID_STATE`;
- or one of the codes above.

### 2.3 Unapplied money (replaces "refunds")

`GET /api/manager/after-sales/unapplied-money?page=1&pageSize=20` (Manager / Admin) — a read-only ledger:

```json
{ "items": [ { "recordId": "…", "amount": 17100000, "reason": "Payment 4711 received but not applied: The contract was already paid by another attempt.",
  "customerUserId": "…", "paymentAttemptId": "…", "paymentAttemptItemId": null, "contractId": null, "subscriptionId": null, "quotationId": null,
  "recordedAt": "2026-12-12T09:00:00+07:00" } ], "page": 1, "pageSize": 20, "totalItems": 1, "totalPages": 1 }
```

- The `status` query parameter and the fields `status`, `approvedAmount`, `refundedAt` and `requestId` were removed.
- Nothing can be resolved here: any settlement with the customer happens outside the system.

### 2.4 Payment status

- A second successful PayOS payment of an already-paid contract is now **`REVIEW_REQUIRED`**, like a wrong amount. Its money appears in the unapplied ledger.
- **`REFUND_REQUIRED` is never written any more.** Old rows can still show it; display it like `REVIEW_REQUIRED` ("Đã nhận, chưa áp dụng").
- Unchanged and still working:
  - cancelling an unpaid attempt (`…/payment/cancel`);
  - expired or failed attempts;
  - a new attempt;
  - duplicate webhooks (no double payment).

---

## 3. Mobile — Technician app

- **Survey**: the three checkboxes and the reason (§2.1). Remove:
  - the "conditions" confirmation;
  - the legal-documents multi-select;
  - the required site-access / safety-conditions inputs (optional free text may stay).
- **Quotation**: only a `FEASIBLE` survey can be quoted (`409 QUOTATION_SURVEY_NOT_FEASIBLE`).
- **Start** — one button, no body:

  ```
  POST /api/technicians/me/installation-projects/{projectId}/start
  ```

  - Response: the technician view with `status: "IN_PROGRESS"`. Idempotent.
  - Errors:
    - `409 INSTALLATION_CONTRACT_NOT_PAID`;
    - `409 INSTALLATION_SURVEY_NOT_VALID`;
    - `409 INSTALLATION_ASSIGNMENT_NOT_ACCEPTED`;
    - `409 INSTALLATION_INVALID_STATE`;
    - `404 INSTALLATION_PROJECT_NOT_FOUND` (not your current assignment).
  - A body sent by an older app is ignored.
- Remove the "Site safety check" screen and the `safety-check` call.
- Cash confirmation and the rest of the installation (evidence, equipment, completion report) are unchanged.

## 4. Mobile — Customer app

- No change to signing or payments.
- No refund wording. A payment `REVIEW_REQUIRED` (or older `REFUND_REQUIRED`) shows as "SmartSolar đã nhận khoản tiền, đang được đối soát".
- Installation: `SCHEDULED` → `IN_PROGRESS` when the technician starts. Acceptance no longer waits for any paperwork.

## 5. Web — Manager

- Remove the legal-documents checklist screen and actions. `PUT /api/installation-projects/{projectId}/checklist/{itemId}` → **410**.
- The project view still lists older checklist rows (`checklist`) as read-only history; they never block.
- Show `startConditions` (§2.2).
- No readiness approval: the readiness routes remain **410**.
- Contract review / countersignature is unchanged. The signing package blocker `SURVEY_NOT_FEASIBLE` covers every non-`FEASIBLE` survey. `SURVEY_CONDITIONS_NOT_CONFIRMED` no longer exists.

## 6. Web — Sales / Admin / dashboards (no refunds)

- **Remove the refund screens.** These routes now answer **410 `ENDPOINT_RETIRED`** (`details.replacement` names the unapplied ledger):
  - `GET /api/sales/after-sales/refunds`;
  - `POST /api/sales/after-sales/refunds/{refundId}/settle`;
  - `POST /api/sales/after-sales/pickup-items/{pickupItemId}/financial-review`.
- A failed paid repair is recorded (event `PAID_REPAIR_NOT_COMPLETED`; Admins are notified):
  - the pickup item shows `financialResolutionStatus: "UNRESOLVED_PAID_REPAIR"`, read-only;
  - older items can show `REFUND_PENDING`, `REFUNDED`, `NO_REFUND_DUE` or `REQUIRES_FINANCIAL_REVIEW` as history;
  - nothing blocks the request's closure any more.
- Sales can no longer upload `PAYMENT_EVIDENCE` (`403 FILE_UPLOAD_NOT_ALLOWED`); only the Admin can, for legacy 100 % cash.
- Dashboards:
  - `GET /api/admin/after-sales/dashboard`: metrics `refunded` and `net_collected` are **removed**. `collected_total` = applied + unapplied.
  - `GET /api/admin/after-sales/dashboard/overview`: `refundRecordsByStatus` is replaced by **`unappliedPayments`** `{ "key": "UNAPPLIED_PAYMENTS", "count": 1, "amount": 17100000 }`.
  - `GET /api/admin/finance/overview`: the `refunded` bucket is **removed**; `unapplied` stays.
- Paid work cancellation stays refused (`409 AFTER_SALES_PAID_CANCELLATION_UNSUPPORTED`). The message now says that SmartSolar does not support refunds in the application.

---

## 7. Retired / changed routes

| Route | Now |
|---|---|
| `POST /api/technicians/me/appointments/{appointmentId}/onsite-survey/conditions/confirm` | **410** (no conditional conclusions) |
| `POST /api/technicians/me/installation-projects/{projectId}/safety-check` | **410** |
| `PUT /api/installation-projects/{projectId}/checklist/{itemId}` | **410** (no legal-document checklist) |
| `POST /api/technicians/me/installation-projects/{projectId}/start` | no body; gates of §2.2 only |
| `PUT` / `POST …/onsite-survey`, `…/amendments`, `…/complete` | three criteria `SUITABLE` / `NOT_SUITABLE`; derived conclusion; `requiredPermits` removed |
| `GET /api/manager/installation-projects/{id}/readiness`, `POST` same, `GET /api/staff/installation-projects/{id}/readiness` | **410** (unchanged) |
| Refund routes (`/api/sales/after-sales/refunds…`, `…/financial-review`) | **410** (unchanged) |

Error codes removed:
- `CONTRACT_SURVEY_CONDITIONS_NOT_CONFIRMED`;
- `INSTALLATION_SURVEY_CONDITIONS_NOT_CONFIRMED`;
- `INSTALLATION_SITE_SAFETY_NOT_CONFIRMED`;
- `INSTALLATION_SITE_ISSUE_REPORTED`;
- `INSTALLATION_CHECKLIST_INCOMPLETE`;
- `INSTALLATION_PREREQUISITE_*`;
- `INSTALLATION_EXEMPTION_EVIDENCE_REQUIRED`;
- `INSTALLATION_CHECKLIST_WAIVER_REASON_REQUIRED`;
- `INSTALLATION_CHECKLIST_ITEM_NOT_FOUND`.

Notification removed: `SITE_SAFETY_ISSUE_REPORTED`.

## 8. Checklist

- **Mobile technician:**
  - three survey checkboxes and the reason;
  - remove conditions / permits / safety-check screens;
  - one-tap Start.
- **Mobile customer:** no refund wording.
- **Manager web:**
  - remove the document checklist actions;
  - show `startConditions`;
  - checklist rows read-only.
- **Sales / Admin web:** no refund screens; unapplied ledger read-only; dashboards updated (§6).
