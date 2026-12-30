BEGIN;
CREATE SEQUENCE IF NOT EXISTS dms_cr_number_seq;
CREATE TABLE IF NOT EXISTS dms_cr_department_heads (
    department_id uuid NOT NULL REFERENCES dms_dropdown_items,
    user_id uuid NOT NULL REFERENCES dms_users,
    PRIMARY KEY (department_id, user_id)
);
CREATE TABLE IF NOT EXISTS dms_change_requests (
    id uuid PRIMARY KEY,
    number text NOT NULL UNIQUE,
    title text NOT NULL,
    requester_id uuid NOT NULL REFERENCES dms_users,
    owner_id uuid NOT NULL REFERENCES dms_users,
    department_id uuid NOT NULL REFERENCES dms_dropdown_items,
    affected_department_ids uuid[] NOT NULL DEFAULT '{}',
    no_other_departments boolean NOT NULL DEFAULT false,
    category text NOT NULL DEFAULT '',
    source text NOT NULL DEFAULT '',
    product_design boolean NOT NULL DEFAULT false,
    external_reference text NOT NULL DEFAULT '',
    document_id uuid REFERENCES dms_documents,
    audit_record_id uuid REFERENCES dms_audit_records,
    classification text NOT NULL DEFAULT '' CHECK (classification IN ('','minor','major')),
    purpose_benefit text NOT NULL DEFAULT '',
    description text NOT NULL DEFAULT '',
    affected_processes text NOT NULL DEFAULT '',
    affected_documents text NOT NULL DEFAULT '',
    affected_systems text NOT NULL DEFAULT '',
    affected_customers text NOT NULL DEFAULT '',
    affected_suppliers text NOT NULL DEFAULT '',
    consequences_risks text NOT NULL DEFAULT '',
    risk_register_reference text NOT NULL DEFAULT '',
    qms_integrity text NOT NULL DEFAULT '',
    resources_information text NOT NULL DEFAULT '',
    responsibilities_authorities text NOT NULL DEFAULT '',
    communication_training text NOT NULL DEFAULT '',
    implementation_plan text NOT NULL DEFAULT '',
    effectiveness_criteria text NOT NULL DEFAULT '',
    target_date date,
    review_date date,
    status text NOT NULL CHECK (status IN ('draft','submitted','returned','approved','rejected','implemented','closed','further_action','cancelled')),
    stage text NOT NULL DEFAULT '',
    revision integer NOT NULL DEFAULT 1,
    version integer NOT NULL DEFAULT 1,
    first_submitted_at timestamptz,
    implemented_at timestamptz,
    evaluation text NOT NULL DEFAULT '',
    evaluated_at timestamptz,
    evaluated_by uuid REFERENCES dms_users,
    follow_up_id uuid REFERENCES dms_change_requests,
    follow_up_pcar_id uuid REFERENCES dms_tasks,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_cr_department ON dms_change_requests(department_id, status);
CREATE INDEX IF NOT EXISTS ix_cr_owner ON dms_change_requests(owner_id, status);
CREATE INDEX IF NOT EXISTS ix_cr_affected ON dms_change_requests USING gin(affected_department_ids);
COMMIT;
