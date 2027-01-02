-- Incident-specific. Stop the API before running against the January 1 candidate.
BEGIN;
SET LOCAL lock_timeout = '5s';

DO $repair$
DECLARE
    installed_version integer;
    relation_name text;
    has_rows boolean;
BEGIN
    IF current_database() <> 'dms_recovered_20270101' THEN
        RAISE EXCEPTION 'This repair is restricted to dms_recovered_20270101';
    END IF;

    -- A fresh namespace needs no preparation. Hangfire will install its tables.
    IF NOT EXISTS (
        SELECT 1 FROM information_schema.columns
        WHERE table_schema = 'hangfire' AND table_name = 'lock' AND column_name = 'updatecount'
    ) THEN
        RAISE NOTICE 'No schema-only Hangfire repair needed';
        RETURN;
    END IF;

    IF to_regclass('hangfire.schema') IS NOT NULL THEN
        LOCK TABLE hangfire.schema IN ACCESS EXCLUSIVE MODE;
        SELECT max(version::integer) INTO installed_version FROM hangfire.schema;
        IF installed_version >= 4 THEN
            RAISE NOTICE 'Hangfire already records migration 4 or later';
            RETURN;
        END IF;
    END IF;
    IF to_regnamespace('hangfire_before_recovery_20270101') IS NOT NULL THEN
        RAISE EXCEPTION 'A preserved Hangfire schema already exists. Inspect both copies before proceeding';
    END IF;

    -- The DMS backup exports public data only. A schema-only restore may include
    -- modern Hangfire tables without the rows recording the migrations that built them.
    FOR relation_name IN SELECT relname FROM pg_class
        WHERE relnamespace = 'hangfire'::regnamespace AND relkind IN ('r', 'p')
          AND relname <> 'schema' ORDER BY relname
    LOOP
        EXECUTE format('LOCK TABLE hangfire.%I IN ACCESS EXCLUSIVE MODE', relation_name);
        EXECUTE format('SELECT EXISTS (SELECT 1 FROM hangfire.%I)', relation_name) INTO has_rows;
        IF has_rows THEN
            RAISE EXCEPTION 'hangfire.% contains data. Repair stopped for review', relation_name;
        END IF;
    END LOOP;

    ALTER SCHEMA hangfire RENAME TO hangfire_before_recovery_20270101;
    CREATE SCHEMA hangfire AUTHORIZATION dms_runtime;
    RAISE NOTICE 'Preserved the old Hangfire schema and prepared an empty schema for dms_runtime';
END;
$repair$;
COMMIT;
