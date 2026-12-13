-- SmartSolar — B2C cleanup (2026-12-14): READ-ONLY audit of corporate-customer data.
-- Purpose: measure exactly what migration 20261213142632_RemoveCorporateCustomerFields would delete, before anyone approves it.
-- Safety: every statement only reads. The transaction is READ ONLY (any write fails) and is rolled back at the end.
-- Run against a restored backup first; on a shared database run it with an account that has no write privilege.

BEGIN TRANSACTION READ ONLY;

-- 1. Customers by type (NULL = never classified). Every non-NULL customer_type value is lost by the migration.
SELECT customer_type, count(*) AS customers
FROM customer
GROUP BY customer_type
ORDER BY customer_type NULLS FIRST;

-- 2. Non-null customer-side corporate fields (the data the migration drops).
SELECT count(*) FILTER (WHERE customer_type IS NOT NULL)                  AS with_customer_type,
       count(*) FILTER (WHERE customer_type = 'Business')                  AS business_customers,
       count(*) FILTER (WHERE company_name IS NOT NULL AND btrim(company_name) <> '') AS with_company_name,
       count(*) FILTER (WHERE tax_code IS NOT NULL AND btrim(tax_code) <> '')         AS with_tax_code,
       count(*)                                                            AS all_customers
FROM customer;

-- 3. The individual rows that would lose data (identity of the account, never the password or tokens).
SELECT c.id AS customer_id, c.user_id, u.email, u.full_name, c.customer_type, c.company_name, c.tax_code
FROM customer c
LEFT JOIN user_account u ON u.id = c.user_id
WHERE c.customer_type IS NOT NULL
   OR (c.company_name IS NOT NULL AND btrim(c.company_name) <> '')
   OR (c.tax_code IS NOT NULL AND btrim(c.tax_code) <> '')
ORDER BY c.customer_type NULLS LAST, c.company_name;

-- 4. Contracts whose supplement holds customer-side corporate particulars (keys only; values are not selected).
--    Signed contracts (a signing snapshot exists) are frozen and never changed; unsigned drafts lose these keys at their next finalization.
SELECT cc.id AS contract_id, cc.contract_number, cc.status,
       EXISTS (SELECT 1 FROM contract_signing_snapshot s WHERE s.contract_id = cc.id) AS has_signing_snapshot,
       (SELECT string_agg(k, ', ' ORDER BY k)
          FROM jsonb_object_keys(cc.supplement_json::jsonb) AS k
         WHERE lower(replace(replace(k, '_', ''), '-', '')) IN
               ('companyname', 'businessname', 'enterprisename', 'taxcode', 'taxnumber', 'businessregistrationnumber',
                'representativename', 'representativetitle', 'representativeposition', 'representativephone', 'representativeemail')) AS corporate_keys
FROM customer_contract cc
WHERE cc.supplement_json IS NOT NULL
  AND EXISTS (SELECT 1 FROM jsonb_object_keys(cc.supplement_json::jsonb) AS k
               WHERE lower(replace(replace(k, '_', ''), '-', '')) IN
                     ('companyname', 'businessname', 'enterprisename', 'taxcode', 'taxnumber', 'businessregistrationnumber',
                      'representativename', 'representativetitle', 'representativeposition', 'representativephone', 'representativeemail'))
ORDER BY has_signing_snapshot, cc.contract_number;

-- 5. Dependencies on the three columns (expected: none besides the table itself — no index, constraint or view).
SELECT 'index' AS kind, indexname AS name, indexdef AS definition
FROM pg_indexes
WHERE tablename = 'customer' AND (indexdef ILIKE '%customer_type%' OR indexdef ILIKE '%company_name%' OR indexdef ILIKE '%tax_code%')
UNION ALL
SELECT 'constraint', conname, pg_get_constraintdef(oid)
FROM pg_constraint
WHERE conrelid = 'customer'::regclass
  AND (pg_get_constraintdef(oid) ILIKE '%customer_type%' OR pg_get_constraintdef(oid) ILIKE '%company_name%' OR pg_get_constraintdef(oid) ILIKE '%tax_code%')
UNION ALL
SELECT 'view', table_name, view_definition
FROM information_schema.views
WHERE view_definition ILIKE '%customer_type%' OR view_definition ILIKE '%company_name%';

ROLLBACK;
