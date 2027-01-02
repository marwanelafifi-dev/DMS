# DMS incident containment and recovery on Ubuntu

The API reported a successful restore of `tokprobe.sql` on January 2, 2027 at 01:16:08 UTC (03:16:08 Cairo). DMS recorded the ID associated with Marwan’s Full Access account. This identifies the identity accepted by the API. The human operator, credential source, original contents of the uploaded file and connection to the Anthropic alert remain unknown. The later SSH commands shown copied a backup and loaded it into a separate check database. The checked January 1 copy contains 194 users, 7 roles, 995 documents and 1,155 file versions. The live `dms` tables previously returned zero users, roles and documents.

## 1. Contain the incident and keep the evidence

From a trusted device, open the [Claude Console API keys page](https://platform.claude.com/settings/keys) directly. Delete the flagged key, check usage and spend by workspace/key, save the usage records and report unfamiliar charges. Keep the replacement out of the affected installation until it has been secured. See [Anthropic’s incident instructions](https://support.claude.com/en/articles/8384961-what-should-i-do-if-i-suspect-my-api-key-has-been-compromised).

Run the following in the Ubuntu SSH session. These commands interrupt the DMS application. PostgreSQL and MinIO remain available for evidence collection. If the API/web are already paused, leave them paused. Stopping the named DMS tunnel leaves the separately named intranet connector running. Also restrict any separate published origin or LAN access to the DMS gateway during review.

```bash
cd /opt/dms
docker inspect dms-api-1 --format '{{index .Config.Labels "com.docker.compose.project.config_files"}}'
export COMPOSE_PROJECT_NAME=dms
export COMPOSE_FILE="$(docker inspect dms-api-1 --format '{{index .Config.Labels "com.docker.compose.project.config_files"}}' | tr ',' ':')"
docker compose --profile tunnel stop cloudflared
docker compose pause api web
```

Keep a protected off-host copy of the already saved incident log, original January 1 ZIP, deployment configuration, PostgreSQL evidence snapshot, MinIO and Data Protection key volume. Restrict access to these copies. Take a VM/storage snapshot through your infrastructure team and retain the original volumes. Preserve Cloudflare request logs, Google Workspace sign-in and token events, Ubuntu SSH/sudo logs and provider usage. Correlate earlier restore attempts and successful requests with request identifiers and UTC times. The accepted DMS ID alone cannot identify a person or establish a Google login. Store raw logs privately.

Revoke the affected account’s Google sessions and unfamiliar OAuth grants from the Workspace admin console. Review SSH keys, Docker group membership, cloud tunnel routes, external backup destinations and privileged accounts. If host or database-owner compromise is possible, stage on a clean VM using trusted deployment sources and schema. Rotate any exposed service keys on clean systems, including SMTP/SMB, storage and Google service credentials as applicable. Coordinate shared credentials with their other consumers. Provision an application credential scoped to the existing DMS MinIO bucket, with bucket listing and object read/write/delete as required. Set the pair `DMS_STORAGE_ACCESS_KEY` and `DMS_STORAGE_SECRET_KEY` together. Compose otherwise uses the existing storage credential. The API rejects a missing or example storage secret. Preserve the old Data Protection key ring securely so previously encrypted settings can be recovered during rotation.

## 2. Install the source patch and verify files

On Windows in the DMS checkout, transfer the patch. The source baseline is `a3d54085d00a`.

```powershell
scp .\artifacts\dms-security-recovery.patch dms@192.168.1.185:~/
```

In the same Ubuntu SSH session run the following. If the patch check fails, reconcile the deployed revision and existing local changes before applying. Keep the original source and logs available.

```bash
cd /opt/dms
git status --short
git apply --check ~/dms-security-recovery.patch && git apply ~/dms-security-recovery.patch
docker compose config --quiet
docker compose build api web ocr-rag
python3 scripts/verify-recovery-objects.py /var/tmp/dms-jan01.TIAqdnnc dms_check_20270101
```

The verifier requires an archived file for every current or undeleted version, including versions belonging to recycled documents. Deleted historical versions still require their files when referenced by approvals, OCR records, signatures or audit-cycle evidence. DMS can remove the file for other deleted historical rows. The verifier counts those omissions and compares every manifest object byte-for-byte against the live MinIO bucket. A missing required file or a byte mismatch blocks switchover. Recover missing or different objects to an isolated bucket and review them with the data owner. Preserve any newer objects or versions.

## 3. Prepare a separate candidate

Confirm the January 1 recovery point is acceptable and reconcile any January 1–2 business changes. Inspect both privileged accounts and their Google identities privately. Review stored backup destinations and outstanding jobs **before any API startup**. The following query shows destinations without displaying their credentials.

```bash
docker compose exec -T postgres psql -X -U dms_app -d dms_check_20270101 <<'SQL'
SELECT u.email, u.is_active, u.role
FROM dms_users u JOIN dms_page_access_roles r USING (role)
WHERE r.bypass_folder_permissions;
SELECT value::jsonb->>'DestinationPath' AS local_path,
       value::jsonb#>>'{NetworkShare,Host}' AS smb_host,
       value::jsonb#>>'{NetworkShare,ShareName}' AS smb_share,
       value::jsonb#>>'{NetworkShare,SubPath}' AS smb_path
FROM dms_app_settings WHERE key = 'scheduled_backup_config';
SELECT to_regclass('hangfire.jobqueue') AS job_queue;
-- When present, inspect the queue before startup. A clean data-only recovery may have no Hangfire schema.
SQL
```

Confirm the destination values with the backup operator. In a legacy configuration with different JSON property casing, inspect only the destination fields locally. Check that production uses the deployed schema expected by this release, the named MinIO and Data Protection volumes are mounted, and there is disk space for a database copy and three images. Run the staging helper only on the intended PostgreSQL cluster. It creates `dms_recovered_20270101` from the validated check database, applies migrations 157 and 158 there, creates a restricted database login and writes a private candidate environment with fresh JWT and database credentials. The helper stops on an existing candidate or configured runtime password. A partially prepared candidate can be inspected and resumed manually. It does not switch traffic.

```bash
bash scripts/stage-security-recovery.sh
```

For fresh installations, migrations 157–159 run through the PostgreSQL container’s initialization process. Set unique secrets in `.env` before first start. For a standard upgrade, apply 157 and 158 to the intended database and set the runtime password with 159 before starting the new API. Keep the database owner credential with the operator. The API uses `dms_runtime`, which has application DML grants and owns the Hangfire schema. The startup check rejects a production connection with excessive database privileges. Local passwords with unknown change dates start their 90-day expiry period on migration when expiry is enabled. A change to the multiple-session policy signs everyone out. Emergency full backup downloads, new backup destinations and bulk clearing are disabled by default. Database truncation also requires explicit database privileges. The HTTP SQL restore route has been removed.

On a fresh installation with an uninitialized seeded administrator, bootstrap that one local account from the host after provisioning the schema and secrets. Existing passwords are protected from replacement by this command.

```bash
read -rs -p 'Initial admin password: ' initial_password
printf '\n'
printf '%s\n' "$initial_password" | docker compose run --rm -T --no-deps --entrypoint dotnet api /app/DMS.Api.dll bootstrap-admin
unset initial_password
```

## 4. Cut over after approval

Use the private candidate environment path printed by the staging helper. Review existing environment overrides, mounts, provider configuration, and external destinations before proceeding. Keep public ingress restricted throughout acceptance. Have IT also verify the recovered accounts, locally configured passwords, authorized SSH keys and known service credentials. Rotate exposed passwords and stop any unapproved integration before starting background workers.

From `/opt/dms`, enter the candidate path when prompted. These commands activate the January 1 copy and restart the API, web and OCR services using the newly built images. PostgreSQL and MinIO continue on their existing volumes. The old database remains available as evidence. Switching the API connection affects where all subsequent writes go.

```bash
read -r -p 'Private candidate.env path from staging: ' candidate_env
test -f "$candidate_env" && test -s "$candidate_env" || exit 1
umask 077
saved_env=$(mktemp "$HOME/dms-before-cutover.XXXXXXXX")
cp .env "$saved_env"
install -m 600 "$candidate_env" .env.dms-cutover && mv -f .env.dms-cutover .env
docker compose config --quiet &&
docker compose up -d --no-deps --force-recreate ocr-rag api web
docker compose ps api web ocr-rag
```

If the paused containers cannot be recreated, keep ingress closed, stop those containers and rerun the recreation command. Check the private API logs locally for startup errors. Confirm `dms_runtime` is connected to the candidate in `pg_stat_activity`. Use an operator-only Cloudflare Access policy or trusted internal test path to verify Google login, user roles, current and historical file download, PDF and Word preview, OCR/search, backups and scheduled jobs. Test a reader account against a private file and an admin action and verify denial. Confirm the obsolete web restore and direct worker paths are unavailable. The derived OCR index rebuilds from current documents. Historical OCR search may take time to populate. A fresh JWT signing secret signs out everyone.

The gateway binds to loopback by default. Cloudflared should connect to `http://traefik:80` on the Compose network. Check the existing router binding and apply the updated Traefik service configuration during the maintenance window with `docker compose up -d --no-deps traefik` before reopening ingress. After acceptance, resume the DMS tunnel under the approved Access policy using `docker compose --profile tunnel start cloudflared`. A deployment intentionally serving LAN clients must set `DMS_GATEWAY_BIND` explicitly and restrict the origin firewall. On a failed acceptance check, keep ingress closed, preserve candidate writes and investigate. Relaunching the old public application would reintroduce the vulnerable restore route.

## Operational follow-through

### Rotate the database owner before reopening production

From the Ubuntu DMS host, run `python3 scripts/rotate-db-owner-password.py`. It generates a 64-character random password for `dms_app`, uses PostgreSQL's password prompt to set it, checks a TCP login to the recovered database, and atomically installs the updated mode-0600 `.env`. Its private pending password lets the same command resume an interrupted update. The API continues using `dms_runtime`. Any external tools that connect as the owner need the new password from the deployment's protected configuration. Role password rotation affects new logins; existing sessions can be reviewed separately. The running database container picks up the new environment value at its next recreation. PostgreSQL enforces the new password immediately. [PostgreSQL psql documentation](https://www.postgresql.org/docs/16/app-psql.html)

Recreate Traefik with the loopback host binding, check `/login` and the expected unauthenticated 401 for `/api/auth/me` through the gateway, then start the existing DMS Cloudflare connector. Use `https://dms.si-wareapps.com` to test Google sign-in and a restored document. The production OAuth redirect URI is `https://dms.si-wareapps.com/api/auth/google/callback`.

### Duplicate Hangfire column during API startup

If the candidate API reports PostgreSQL error 42701 for `lock.updatecount`, stop the API and apply [the Hangfire recovery script](../scripts/prepare-recovery-hangfire.sql) as the database owner to `dms_recovered_20270101` with `psql -X -v ON_ERROR_STOP=1`. Staging now runs this check automatically. A schema-only copy can contain newer scheduler tables while the data-only backup contains only the public schema. The script checks the migration ledger and aborts if any Hangfire table other than the migration ledger contains rows. For the matching empty scheduler it renames the old schema and prepares a fresh namespace owned by `dms_runtime`. Start the existing API container after the transaction succeeds and verify health before reopening ingress.

### Example MinIO password blocks API startup

If the API reports `Configure a unique MinIO credential for the DMS bucket` and both the MinIO root and API secret are confirmed example values, keep the DMS tunnel and Traefik stopped. With the January 1 candidate active and the failing API stopped, run `python3 scripts/repair-recovery-storage.py` from the Ubuntu checkout. The helper preserves a private copy of the active environment, validates the existing storage image and named volume, and rotates the root password during a brief MinIO restart. It provisions an application user scoped to `dms-documents`, checks the known January 1 backup object with that user, and starts the API. The active `.env` now holds the rotated credentials. The earlier `candidate.env` predates the rotation. Other clients using the old root credential require an updated account of their own.

Check the API and MinIO health output while public access is restricted. Review the existing MinIO users, access keys, policies and bucket sharing privately before reopening ingress. Root password rotation leaves previously issued independent credentials in place. See [MinIO root credential configuration](https://github.com/minio/minio/blob/master/docs/config/README.md) and [MinIO policy attachment](https://docs.min.io/aistor/reference/cli/admin/mc-admin-policy/mc-admin-policy-attach/).

Store independent, access-controlled, off-host backups with tested restores. Send restore, backup download, identity, and credential-management events to an off-host log system and alert on unexpected administrative actions and repeated failures. Compare Anthropic usage and Google/Cloudflare events against the incident timeline. Application tests cover the reviewed findings. Host patching, cloud account controls, live access paths and attribution still require verification in the deployed environment.


## Coverage of the 24 reported findings

| Findings | Implemented control |
| --- | --- |
| 1–3 | All account writes and CSV imports require Full Access. Local administrator bootstrap runs on the host and initializes only the seeded account. |
| 4 | A settings allowlist and Full Access checks protect integration settings. Responses and audit views redact credentials. Stored SMTP and SMB credentials are encrypted and bound to the destination and account. |
| 5–7 | The OCR worker is private. The API filters search by current version and file permissions. Production disables storage diagnostics. Historical PDF previews validate the file signature and use PDF.js. |
| 8 | HTTP SQL restore removed. The API uses a restricted database role. Full backup download, destination changes and bulk clear require host opt-in. |
| 9–11 | Google sign-in verifies the managed domain and linked subject. Calendar consent is one-use and bound to the browser and DMS session. Startup rejects missing or known development signing keys. |
| 12–14 | Checkout validates the version’s parent document. History mutation uses file-specific grants. Approval queues check workflow stage and document visibility. |
| 15–18 | Audit-pack export, ISO evidence, permission inventories and reminders check caller scope. Global jobs require operator permission. Duplicate manual scans coalesce. |
| 19–21 | Welcome emails omit passwords. Session expiry, single-session policy, credential changes and server logout are enforced. Shared PostgreSQL limits local password attempts by account and network peer. |
| 22–24 | OCR bounds input, concurrency, processing time and storage. The production Hangfire dashboard is disabled. The browser uses vendor SheetJS 0.20.3. |
