BEGIN;

ALTER TABLE public.dms_users
    ADD COLUMN IF NOT EXISTS credential_version uuid NOT NULL DEFAULT gen_random_uuid(),
    ADD COLUMN IF NOT EXISTS active_session_id uuid,
    ADD COLUMN IF NOT EXISTS password_changed_at timestamptz;

-- Historical password-change dates are unknown. Start their first policy period at rollout.
UPDATE public.dms_users SET password_changed_at = CURRENT_TIMESTAMP
WHERE password_hash IS NOT NULL AND password_changed_at IS NULL;

CREATE OR REPLACE FUNCTION public.dms_track_credentials() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.password_hash IS NOT NULL THEN
            NEW.password_changed_at := COALESCE(NEW.password_changed_at, CURRENT_TIMESTAMP);
        END IF;
    ELSE
        IF NEW.password_hash IS DISTINCT FROM OLD.password_hash THEN
            NEW.password_changed_at := CASE WHEN NEW.password_hash IS NOT NULL THEN CURRENT_TIMESTAMP END;
        END IF;
        IF ROW(NEW.password_hash, NEW.sso_subject, NEW.email, NEW.is_active, NEW.role)
           IS DISTINCT FROM ROW(OLD.password_hash, OLD.sso_subject, OLD.email, OLD.is_active, OLD.role) THEN
            NEW.credential_version := gen_random_uuid();
            NEW.active_session_id := NULL;
        END IF;
    END IF;
    RETURN NEW;
END;
$$;

CREATE OR REPLACE TRIGGER dms_track_credentials BEFORE INSERT OR UPDATE ON public.dms_users
FOR EACH ROW EXECUTE FUNCTION public.dms_track_credentials();

CREATE UNLOGGED TABLE IF NOT EXISTS public.dms_login_limits (
    scope text NOT NULL, bucket integer NOT NULL, window_start timestamptz NOT NULL,
    attempts integer NOT NULL, PRIMARY KEY (scope, bucket)
);

CREATE TABLE IF NOT EXISTS public.dms_revoked_sessions (
    session_id uuid PRIMARY KEY, expires_at timestamptz NOT NULL
);
CREATE INDEX IF NOT EXISTS dms_revoked_sessions_expiry ON public.dms_revoked_sessions (expires_at);

COMMIT;
