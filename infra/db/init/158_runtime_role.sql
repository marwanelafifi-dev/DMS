BEGIN;

DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'dms_runtime') THEN
        CREATE ROLE dms_runtime LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
    END IF;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'dms_runtime' AND
        (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls OR NOT rolcanlogin))
        OR EXISTS (SELECT 1 FROM pg_auth_members WHERE member = 'dms_runtime'::regrole)
        OR EXISTS (SELECT 1 FROM pg_database WHERE datdba = 'dms_runtime'::regrole)
        OR EXISTS (SELECT 1 FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relowner = 'dms_runtime'::regrole)
    THEN RAISE EXCEPTION 'Existing dms_runtime role has unexpected privileges or ownership'; END IF;
END;
$$;

REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO dms_runtime;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO dms_runtime;
REVOKE UPDATE, DELETE, TRUNCATE ON public.dms_audit_trails FROM dms_runtime;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO dms_runtime;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO dms_runtime;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO dms_runtime;

-- Hangfire upgrades its own schema. Existing installs may have initialized it as the cluster owner.
CREATE SCHEMA IF NOT EXISTS hangfire AUTHORIZATION dms_runtime;
ALTER SCHEMA hangfire OWNER TO dms_runtime;
DO $$
DECLARE obj record;
BEGIN
    FOR obj IN SELECT oid::regclass AS relation FROM pg_class
        WHERE relnamespace = 'hangfire'::regnamespace AND relkind IN ('r', 'p')
    LOOP EXECUTE format('ALTER TABLE %s OWNER TO dms_runtime', obj.relation); END LOOP;
    FOR obj IN SELECT oid::regclass AS relation FROM pg_class
        WHERE relnamespace = 'hangfire'::regnamespace AND relkind = 'S'
    LOOP EXECUTE format('ALTER SEQUENCE %s OWNER TO dms_runtime', obj.relation); END LOOP;
    FOR obj IN SELECT oid::regprocedure AS routine FROM pg_proc
        WHERE pronamespace = 'hangfire'::regnamespace AND prokind = 'f'
    LOOP EXECUTE format('ALTER FUNCTION %s OWNER TO dms_runtime', obj.routine); END LOOP;
END;
$$;

DO $$
BEGIN
    IF has_schema_privilege('dms_runtime', 'public', 'CREATE')
        OR has_table_privilege('dms_runtime', 'public.dms_users', 'TRUNCATE')
        OR has_table_privilege('dms_runtime', 'public.dms_audit_trails', 'UPDATE,DELETE,TRUNCATE')
    THEN RAISE EXCEPTION 'Runtime privileges exceed the application grant'; END IF;
END;
$$;
COMMIT;
