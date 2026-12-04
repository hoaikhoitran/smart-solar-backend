-- Extended FK normalization verification (after Up). SELECT-only, READ ONLY transactions, counts only.
-- Expected on the production copy: fks = 293 (unchanged), fks_to_user_account = 87, fks_to_technician_profile = 20, fks_to_customer = 8,
-- unvalidated = 0, actor_marked = 9, customer_marked = 7, key_is_marked_unique_constraint = t, key_index_unchanged = t, chain_to_user_account = t,
-- reserved_builds_left = 0, invalid_indexes = 0. After Down: fks_to_user_account = 103, actor_marked = 0, customer_marked = 0,
-- key_is_marked_unique_constraint = f, key_index_unchanged = t.
\pset pager off
SET default_transaction_read_only = on;
SET statement_timeout = '60s';
BEGIN READ ONLY;
SELECT (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f') AS fks,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f' AND confrelid = 'public.user_account'::regclass) AS fks_to_user_account,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f' AND confrelid = 'public.technician_profile'::regclass) AS fks_to_technician_profile,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND contype = 'f' AND confrelid = 'public.customer'::regclass) AS fks_to_customer,
       (SELECT count(*) FROM pg_constraint WHERE connamespace = 'public'::regnamespace AND NOT convalidated) AS unvalidated,
       (SELECT count(*) FROM pg_constraint WHERE obj_description(oid, 'pg_constraint') = 'smartsolar:created-by-migration:TechnicianActorForeignKeyNormalization'
          AND contype = 'f' AND confrelid = 'public.technician_profile'::regclass AND convalidated) AS actor_marked,
       (SELECT count(*) FROM pg_constraint WHERE obj_description(oid, 'pg_constraint') = 'smartsolar:created-by-migration:CustomerDomainForeignKeyNormalization'
          AND contype = 'f' AND confrelid = 'public.customer'::regclass AND convalidated) AS customer_marked,
       EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'IX_customer_user_id' AND contype = 'u'
               AND obj_description(oid, 'pg_constraint') = 'smartsolar:created-by-migration:CustomerDomainForeignKeyNormalization') AS key_is_marked_unique_constraint,
       EXISTS (SELECT 1 FROM pg_index x JOIN pg_class ic ON ic.oid = x.indexrelid WHERE ic.relname = 'IX_customer_user_id' AND x.indisvalid
               AND pg_get_indexdef(x.indexrelid) = 'CREATE UNIQUE INDEX "IX_customer_user_id" ON public.customer USING btree (user_id)') AS key_index_unchanged,
       EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'FK_customer_user_account_user_id' AND confrelid = 'public.user_account'::regclass AND convalidated) AS chain_to_user_account,
       (SELECT count(*) FROM pg_constraint WHERE conname LIKE 'fkrt\_%') AS reserved_builds_left,
       (SELECT count(*) FROM pg_index x JOIN pg_class c ON c.oid = x.indexrelid WHERE c.relnamespace = 'public'::regnamespace AND NOT x.indisvalid) AS invalid_indexes;
ROLLBACK;
