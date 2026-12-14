# SmartSolar Web & Mobile — formal Vietnamese contract and unlimited terms (backend 2026-12-14)

Backend: branch `release/final-coding`, migration `20261214045751_ContractAndQuotationTermsUnboundedText`. No route, request or response field was added, removed or renamed. Every response keeps the usual `ApiResponse` envelope.

## 1. What changed for clients

| Area | Before | Now |
|---|---|---|
| `terms` of a contract (`contract.terms` in every contract view) | Short payment clauses, at most 8,000 characters | The **formal Vietnamese contract text**, usually 5,000–7,000 characters, and **no upper limit** (it contains the quotation's terms word for word). Lines are separated by `\n`; articles start with `ĐIỀU n. TIÊU ĐỀ`. |
| `terms` of a quotation (`quotation.terms`) | At most 4,000 characters (longer text was cut silently) | **No upper limit**, never cut |
| Staff terms endpoints: `POST /api/quotations/{quotationId}/contracts`, `PUT /api/contracts/{contractId}`, `POST /api/contracts/{contractId}/amendments` | Terms silently cut at 8,000 characters | Stored in full (surrounding whitespace removed). The request body is limited to **1 MiB**; a larger body gets **413** from the server, which may not use the `ApiResponse` envelope. |
| Payment timing in the signing content: `signingContent.paymentObligations[].dueText` from `GET /api/customers/me/contracts/{id}/signing` (customer) and `GET /api/contracts/{id}/signing` (staff) | Older contracts: "Sau khi khách hàng ký và đại diện có thẩm quyền của SmartSolar ký xác nhận hợp đồng" / "Sau khi khách hàng nghiệm thu công trình" | New contracts: **"Sau khi hai bên hoàn tất ký kết hợp đồng"** / **"Sau khi Bên B xác nhận nghiệm thu hệ thống"**. Older signed contracts keep their own texts; always show the value returned, never a hard-coded one. |
| Balance deadline | Acceptance + 72 hours | **Unchanged.** It is operational only: the contract and its PDF no longer state an hour count. Payment screens keep showing the real deadline from `installments[].dueAt`. |
| Final contract PDF: `GET .../signing/final-document` and `.../final-document/url` | Noto Sans, sections 1–6 | Times New Roman–compatible font (Tinos), national motto, THÔNG TIN CÁC BÊN, ĐIỀU 1–10 and two signature columns. Same routes and fields. Contracts signed earlier keep their own layout. |

## 2. Web changes required

1. `src/common/contract.ts`: remove `termsLength: 8000`, and any `maxLength` or validation built on it, from `ContractTermsDialog`.
2. `src/common/quotation.ts`: remove `termsLength: 4000` and the `maxLength={QUOTATION_LIMITS.termsLength}` in `QuotationHeaderDialog.tsx`. No backend route currently accepts quotation terms from a client, so this only removes an outdated limit.
3. `src/features/contracts/contractRules.ts`: delete the comment "Điều khoản dài hơn bị backend cắt (Trim 8000)", which is no longer true.
4. Show contract terms in a scrollable area with `white-space: pre-line`, without truncating or adding "…". Ideally show the `ĐIỀU n.` lines as headings. Browser printing (`contractPrint.ts`) must let long terms run onto several pages.
5. Wording outside the contract that mentions "72 giờ" (payment-plan panels) may stay: it describes the operational deadline, not the contract.

## 3. Mobile changes required

1. Show `quotation.terms` and any contract terms in a scrolling view, without `numberOfLines` or other truncation. Texts of 20,000+ characters are valid.
2. If the app shows payment timing from the signing content, use `dueText` exactly as returned. The due date and time still come from `dueAt`.
3. No API, model or deep-link change is needed.

## 4. Release order

1. Apply `guides/sql/CONTRACT_AND_QUOTATION_TERMS_UNBOUNDED_TEXT_DEPLOY_IDEMPOTENT.sql`, or let the new API apply the migration. Older API builds keep working against the new columns.
2. Deploy the backend.
3. Release Web and Mobile. Until they are updated, they keep their own 4,000 / 8,000-character input limits; nothing breaks, but longer text cannot be typed in.
