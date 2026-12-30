BEGIN;
ALTER TABLE dms_page_access_roles
    ADD COLUMN IF NOT EXISTS can_create_change_requests boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS can_raise_change_requests boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS can_review_change_requests boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS can_approve_minor_changes boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS can_approve_major_changes boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS can_close_change_requests boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS can_view_all_change_requests boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS can_cancel_change_requests boolean NOT NULL DEFAULT false;
-- Supply all boolean fields explicitly, including historical columns with permissive defaults.
DO $role_seed$
DECLARE columns_sql text; values_sql text;
BEGIN
    SELECT string_agg(quote_ident(column_name),',' ORDER BY ordinal_position),
           string_agg(CASE WHEN column_name='can_approve_major_changes' THEN 'true' ELSE 'false' END,',' ORDER BY ordinal_position)
    INTO columns_sql, values_sql FROM information_schema.columns
    WHERE table_schema=current_schema() AND table_name='dms_page_access_roles' AND data_type='boolean';
    EXECUTE format('INSERT INTO dms_page_access_roles(role,%s) VALUES (%L,%s) ON CONFLICT DO NOTHING',columns_sql,'Top Management',values_sql);
END $role_seed$;
UPDATE dms_page_access_roles SET can_approve_major_changes=true WHERE role='Top Management';
UPDATE dms_page_access_roles SET can_create_change_requests=true, can_raise_change_requests=true, can_approve_minor_changes=true
WHERE role NOT IN ('Top Management','No Access');
UPDATE dms_page_access_roles SET can_review_change_requests=true, can_close_change_requests=true WHERE role='Quality';
UPDATE dms_page_access_roles SET can_view_all_change_requests=true, can_cancel_change_requests=true WHERE role IN ('Quality','Full Access');
ALTER TABLE dms_notifications ADD COLUMN IF NOT EXISTS change_request_id uuid REFERENCES dms_change_requests ON DELETE SET NULL;
CREATE TABLE IF NOT EXISTS dms_cr_reminder_claims (
    change_request_id uuid NOT NULL REFERENCES dms_change_requests ON DELETE CASCADE, revision integer NOT NULL,
    deadline date NOT NULL, kind text NOT NULL, stage text NOT NULL, recipient_id uuid NOT NULL REFERENCES dms_users,
    PRIMARY KEY(change_request_id,revision,deadline,kind,stage,recipient_id)
);
ALTER TABLE dms_cr_reminder_claims ADD COLUMN IF NOT EXISTS claimed_on date NOT NULL DEFAULT current_date;
CREATE TABLE IF NOT EXISTS dms_cr_mail_queue (
    notification_id uuid PRIMARY KEY REFERENCES dms_notifications ON DELETE CASCADE,
    actor_id uuid NOT NULL, available_at timestamptz NOT NULL DEFAULT now()
);
COMMIT;
