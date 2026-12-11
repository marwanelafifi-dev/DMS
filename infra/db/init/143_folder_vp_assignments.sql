-- VP reviewers are explicitly assigned to each document's own folder.
CREATE TABLE IF NOT EXISTS dms_folder_vps (
    folder_id UUID NOT NULL REFERENCES dms_folders(folder_id) ON DELETE CASCADE,
    user_id UUID NOT NULL REFERENCES dms_users(user_id) ON DELETE CASCADE,
    PRIMARY KEY (folder_id, user_id)
);
CREATE INDEX IF NOT EXISTS idx_folder_vps_user ON dms_folder_vps(user_id);
