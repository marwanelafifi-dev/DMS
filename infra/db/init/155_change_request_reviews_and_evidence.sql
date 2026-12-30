BEGIN;
CREATE TABLE IF NOT EXISTS dms_cr_reviews (
    id uuid PRIMARY KEY, change_request_id uuid NOT NULL REFERENCES dms_change_requests ON DELETE CASCADE,
    revision integer NOT NULL, department_id uuid NOT NULL REFERENCES dms_dropdown_items,
    reviewer_id uuid NOT NULL REFERENCES dms_users, decided_at timestamptz,
    UNIQUE(change_request_id, revision, department_id)
);
CREATE TABLE IF NOT EXISTS dms_cr_revisions (
    change_request_id uuid NOT NULL REFERENCES dms_change_requests ON DELETE CASCADE,
    revision integer NOT NULL, snapshot jsonb NOT NULL,
    PRIMARY KEY(change_request_id, revision)
);
CREATE TABLE IF NOT EXISTS dms_cr_attachments (
    id uuid PRIMARY KEY, change_request_id uuid NOT NULL REFERENCES dms_change_requests ON DELETE CASCADE,
    file_name text NOT NULL, object_key text NOT NULL, content_type text NOT NULL,
    implementation boolean NOT NULL, revision integer NOT NULL, uploaded_by uuid NOT NULL REFERENCES dms_users,
    created_at timestamptz NOT NULL
);
CREATE TABLE IF NOT EXISTS dms_cr_pcars (
    change_request_id uuid NOT NULL REFERENCES dms_change_requests ON DELETE CASCADE,
    task_id uuid NOT NULL REFERENCES dms_tasks ON DELETE CASCADE,
    PRIMARY KEY(change_request_id,task_id)
);
CREATE INDEX IF NOT EXISTS ix_cr_pcar_task ON dms_cr_pcars(task_id);
COMMIT;
