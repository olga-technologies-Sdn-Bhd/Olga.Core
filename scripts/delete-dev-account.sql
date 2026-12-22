-- Internal companion to Delete-DevAccount.ps1. All values enter through psql literals.
\set ON_ERROR_STOP on
BEGIN;
SET LOCAL lock_timeout = '10s';
SET LOCAL statement_timeout = '120s';
SELECT set_config('olga.delete_member_id', :'member_id', true) AS ignored \gset
SELECT set_config('olga.delete_apply', :'apply', true) AS ignored \gset
SELECT set_config('olga.actor_id', 'dev-account-reset', true) AS ignored \gset

CREATE TEMP TABLE delete_rows (
    table_id oid NOT NULL,
    row_key jsonb NOT NULL,
    PRIMARY KEY (table_id, row_key)
) ON COMMIT DROP;
CREATE TEMP TABLE delete_tables (table_id oid PRIMARY KEY, key_sql text NOT NULL) ON COMMIT DROP;

DO $plan$
DECLARE
    t record;
    f record;
    predicate text;
    added integer;
    total_added integer;
    target_member text := current_setting('olga.delete_member_id');
BEGIN
    IF current_database() <> 'olga_connect_dev' THEN
        RAISE EXCEPTION 'Only olga_connect_dev is allowed';
    END IF;
    IF length(target_member) NOT BETWEEN 1 AND 64 THEN
        RAISE EXCEPTION 'Invalid member_id';
    END IF;
    -- Stabilize metadata and rows, including tables reached through foreign keys.
    -- This dev maintenance operation requires every writer to be stopped first.
    FOR t IN
        SELECT c.oid FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname IN ('iam','core','social','chat','event','storage','nlp','notification','consent','ops','analytics')
          AND c.relkind IN ('r','p') ORDER BY c.oid
    LOOP
        EXECUTE format('LOCK TABLE %s IN ACCESS EXCLUSIVE MODE', t.oid::regclass);
    END LOOP;
    IF NOT EXISTS (SELECT 1 FROM iam.member m WHERE m.member_id = target_member) THEN
        RAISE EXCEPTION 'Member not found';
    END IF;
    -- Unknown analytics pseudonyms cannot safely be associated with this member.
    IF EXISTS (SELECT 1 FROM analytics.product_event WHERE member_pseudonym IS NOT NULL) THEN
        RAISE EXCEPTION 'Analytics pseudonyms require an external mapping/erasure first';
    END IF;

    INSERT INTO delete_tables
    SELECT c.oid, 'jsonb_build_object(' || string_agg(format('%L, r.%I', a.attname, a.attname), ', ' ORDER BY k.pos) || ')'
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    JOIN pg_index i ON i.indrelid = c.oid AND i.indisprimary
    CROSS JOIN LATERAL unnest(i.indkey) WITH ORDINALITY k(attnum, pos)
    JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = k.attnum
    WHERE n.nspname IN ('iam','core','social','chat','event','storage','nlp','notification','consent','ops','analytics')
      AND c.relkind IN ('r','p') AND NOT c.relispartition
    GROUP BY c.oid;

    IF EXISTS (
        SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
        WHERE n.nspname IN ('iam','core','social','chat','event','storage','nlp','notification','consent','ops','analytics')
          AND c.relkind IN ('r','p') AND NOT c.relispartition
          AND c.oid NOT IN (SELECT table_id FROM delete_tables)
          AND (a.attname = 'member_id' OR a.attname LIKE '%\_member_id' ESCAPE '\'
            OR a.attname IN ('member_low_id','member_high_id','member_scope_id','requester_id','candidate_id',
                            'actor_id','second_actor_id','resource_id','aggregate_id','subject_reference_id'))
    ) THEN
        RAISE EXCEPTION 'Member-reference table without a primary key; inspect schema before deleting';
    END IF;

    -- Include non-FK references and replay/audit payloads as well as member FKs.
    FOR t IN SELECT * FROM delete_tables LOOP
        SELECT string_agg(format('r.%I::text = $1', a.attname), ' OR ') INTO predicate
        FROM pg_attribute a WHERE a.attrelid = t.table_id AND a.attnum > 0 AND NOT a.attisdropped
          AND (a.attname = 'member_id' OR a.attname LIKE '%\_member_id' ESCAPE '\'
            OR a.attname IN ('member_low_id','member_high_id','member_scope_id','requester_id','candidate_id',
                            'actor_id','second_actor_id','resource_id','aggregate_id','subject_reference_id','trigger_member_id'))
          -- Preserve shared events and peer registrations; detach these below on apply.
          AND NOT (t.table_id = 'event.event'::regclass AND a.attname = 'host_member_id')
          AND NOT (t.table_id = 'event.event_registration'::regclass AND a.attname = 'invited_by_member_id');
        IF t.table_id IN ('ops.outbox_event'::regclass, 'ops.sync_change'::regclass,
                         'ops.background_job'::regclass, 'ops.idempotency_record'::regclass, 'ops.audit_event'::regclass) THEN
            SELECT concat_ws(' OR ', predicate, string_agg(format('strpos(COALESCE(r.%I::text, ''''), $1) > 0', a.attname), ' OR '))
            INTO predicate FROM pg_attribute a WHERE a.attrelid = t.table_id
              AND a.attname IN ('payload_json','response_body','metadata_json') AND NOT a.attisdropped;
        END IF;
        IF predicate IS NOT NULL AND predicate <> '' THEN
            EXECUTE format('INSERT INTO delete_rows SELECT %s, %s FROM %s r WHERE %s ON CONFLICT DO NOTHING',
                t.table_id, t.key_sql, t.table_id::regclass, predicate) USING target_member;
        END IF;
    END LOOP;

    -- Follow actual FK columns, including composite keys and internal bigint keys.
    LOOP
        total_added := 0;
        FOR f IN
            SELECT c.conrelid, c.confrelid, dt.key_sql,
                string_agg(format('r.%I = p.%I', ca.attname, pa.attname), ' AND ' ORDER BY k.pos) AS join_sql
            FROM pg_constraint c JOIN delete_tables dt ON dt.table_id = c.conrelid
            CROSS JOIN LATERAL unnest(c.conkey, c.confkey) WITH ORDINALITY k(child_num, parent_num, pos)
            JOIN pg_attribute ca ON ca.attrelid = c.conrelid AND ca.attnum = k.child_num
            JOIN pg_attribute pa ON pa.attrelid = c.confrelid AND pa.attnum = k.parent_num
            WHERE c.contype = 'f'
              AND NOT (c.conrelid = 'event.event'::regclass AND ca.attname = 'host_member_id')
              AND NOT (c.conrelid = 'event.event_registration'::regclass AND ca.attname = 'invited_by_member_id')
            GROUP BY c.oid, c.conrelid, c.confrelid, dt.key_sql
        LOOP
            EXECUTE format('INSERT INTO delete_rows SELECT %s, %s FROM %s r JOIN %s p ON %s
                JOIN delete_rows d ON d.table_id = %s AND to_jsonb(p) @> d.row_key ON CONFLICT DO NOTHING',
                f.conrelid, f.key_sql, f.conrelid::regclass, f.confrelid::regclass, f.join_sql, f.confrelid);
            GET DIAGNOSTICS added = ROW_COUNT;
            total_added := total_added + added;
        END LOOP;
        EXIT WHEN total_added = 0;
    END LOOP;
    IF EXISTS (SELECT 1 FROM delete_rows WHERE table_id = 'iam.member'::regclass
               AND row_key->>'member_id' <> target_member) THEN
        RAISE EXCEPTION 'Dependency traversal would delete another member';
    END IF;
    -- Fail closed if a referencing table has no supported primary key or is outside our scope.
    IF EXISTS (SELECT 1 FROM pg_constraint c WHERE c.contype = 'f'
        AND c.confrelid IN (SELECT table_id FROM delete_rows)
        AND c.conrelid NOT IN (SELECT table_id FROM delete_tables)) THEN
        RAISE EXCEPTION 'Dependency outside supported tables; inspect schema before deleting';
    END IF;
END $plan$;

SELECT jsonb_build_object(
    'rows', COALESCE((SELECT jsonb_object_agg(table_name, count) FROM
        (SELECT table_id::regclass::text AS table_name, count(*) FROM delete_rows GROUP BY table_id) counts), '{}'::jsonb),
    'blobs', COALESCE((SELECT jsonb_agg(jsonb_build_object('container', f.container_name, 'name', f.blob_path))
        FROM storage.file_asset f JOIN delete_rows d ON d.table_id = 'storage.file_asset'::regclass
        AND to_jsonb(f) @> d.row_key), '[]'::jsonb)
);

DO $delete$
DECLARE
    t record;
    remaining bigint;
    previous_remaining bigint;
    target_member text := current_setting('olga.delete_member_id');
BEGIN
    IF current_setting('olga.delete_apply') <> 'true' THEN RETURN; END IF;
    UPDATE event.event SET host_member_id = NULL WHERE host_member_id = target_member;
    UPDATE event.event_registration SET invited_by_member_id = NULL WHERE invited_by_member_id = target_member;
    -- Retry tables blocked by FK order. Never disable triggers or constraints.
    LOOP
        SELECT count(*) INTO previous_remaining FROM delete_rows;
        EXIT WHEN previous_remaining = 0;
        FOR t IN SELECT DISTINCT table_id FROM delete_rows ORDER BY table_id LOOP
            BEGIN
                EXECUTE format('DELETE FROM %s r USING delete_rows d WHERE d.table_id = %s AND to_jsonb(r) @> d.row_key',
                    t.table_id::regclass, t.table_id);
            EXCEPTION WHEN foreign_key_violation THEN
                NULL; -- A later pass removes the referencing table first.
            END;
            EXECUTE format('DELETE FROM delete_rows d WHERE d.table_id = %s AND NOT EXISTS
                (SELECT 1 FROM %s r WHERE to_jsonb(r) @> d.row_key)', t.table_id, t.table_id::regclass);
        END LOOP;
        SELECT count(*) INTO remaining FROM delete_rows;
        IF remaining = previous_remaining THEN
            RAISE EXCEPTION 'FK cycle or unsupported dependency; database deletion rolled back';
        END IF;
    END LOOP;
    IF EXISTS (SELECT 1 FROM iam.member m WHERE m.member_id = target_member) THEN
        RAISE EXCEPTION 'Member still exists';
    END IF;
END $delete$;
COMMIT;
