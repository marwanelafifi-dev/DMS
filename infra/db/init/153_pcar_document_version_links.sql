ALTER TABLE dms_document_versions
    ADD COLUMN IF NOT EXISTS pcar_id uuid REFERENCES dms_tasks ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS pcar_accepted_by_id uuid REFERENCES dms_users,
    ADD COLUMN IF NOT EXISTS pcar_accepted_at timestamptz;
