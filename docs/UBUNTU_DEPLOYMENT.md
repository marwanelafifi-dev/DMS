# Ubuntu Deployment Runbook

The production-style deployment runs the same Compose project on an x86_64 Ubuntu host. Transfer a logical PostgreSQL dump, the MinIO and OCR named-volume archives, the exact application images, the source release, and the uncommitted `.env` secret file. Do not copy running container filesystems as the source of record.

## Resend missed task assignment notifications

Deploy the API version that includes `notify-task-assignees` and turn on **Global Notification Delivery**. From `/opt/dms`, preview the task numbers with your active Full Access user UUID.

```bash
read -r -p 'Your Full Access DMS user UUID: ' actor_id
docker compose exec -T api dotnet DMS.Api.dll notify-task-assignees \
  --actor "$actor_id" TASK-000024 TASK-000025
```

Review the active individual assignees and group members listed for the selected open or in-progress tasks. When ready, run the same command with `--apply` immediately after `"$actor_id"`. DMS reports in-app delivery and SMTP acceptance for each recipient. The command creates no reminder records and requires no migration. An attempted task-recipient pair is recorded before sending and skipped on subsequent runs. Review the per-recipient output if either channel fails.

## Release existing QMS drafts exempt from the approval workflow

Use [release-qms-exempt-drafts.sql](../scripts/release-qms-exempt-drafts.sql) to preview existing **Draft** documents in **Corporate → QMS** and its subfolders when their category is **Evidence** or **Template**, or their origin is **External**. The preview reports drafts that are in the Recycle Bin, checked out, missing a current file, or already tied to an active approval. Review the **Ready** rows before applying the change.

```bash
docker compose exec -T postgres sh -c \
  'exec psql -P pager=off -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
  < scripts/release-qms-exempt-drafts.sql
```

After reviewing the preview, apply with your active DMS user UUID.

```bash
read -r -p 'Your DMS user UUID: ' actor_id
docker compose exec -T postgres sh -c \
  'exec psql -P pager=off -v ON_ERROR_STOP=1 -v apply=true -v actor_id="$1" -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
  sh "$actor_id" < scripts/release-qms-exempt-drafts.sql
```

The script releases each ready document and its current version and records the change in the audit trail. It uses the saved Doc ID as-is. Check that the released document and audit counts match the plan, then rerun the preview. This script requires no new migration or rebuild.

## Clear existing Doc IDs for exempt documents

Apply migration 150 and deploy the API and web release that exempts **Evidence**, **Template**, and **External** files from new Doc IDs before running the cleanup. The cleanup covers **Corporate → QMS** and all its subfolders. From the DMS checkout, preview the selection first.

```bash
docker compose exec -T postgres sh -c \
  'exec psql -P pager=off -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
  < scripts/clear-exempt-document-ids.sql
```

Review the **Ready** rows. Files in the Recycle Bin, documents without a current uploaded file, and documents with an active release approval appear as skipped. Run the preview again after completing any skipped release approvals.

To apply, enter your active DMS user UUID as the audit actor.

```bash
read -r -p 'Your DMS user UUID: ' actor_id
docker compose exec -T postgres sh -c \
  'exec psql -P pager=off -v ON_ERROR_STOP=1 -v apply=true -v actor_id="$1" -U "$POSTGRES_USER" -d "$POSTGRES_DB"' \
  sh "$actor_id" < scripts/clear-exempt-document-ids.sql
```

The script clears the Doc ID field and writes each previous value to the audit trail in the same transaction. Document UUIDs, versions, file contents, and links remain available. Rerun the preview to confirm the remaining rows and export a fresh master list.

## VP approval and release controls

The VP workflow and release-control update requires migrations 142, 143 and 144
on an existing database, in that order, before rebuilding the API and web. Apply
only migrations not already applied: migration 142 grants VP-stage visibility
to Full Access and re-running it will restore that grant if manually removed.
Use the same Compose files and project options as the running installation.
Migration 144 reconciles only a released document's current version when its
latest recorded workflow explicitly approved that same version. It does not
invent historical reviewers or audit events and does not repair ambiguous rows.

For a database on which none of 142–144 has been applied:

```bash
cd /opt/dms
set -e
for migration in \
  infra/db/init/142_vp_approval_stage.sql \
  infra/db/init/143_folder_vp_assignments.sql \
  infra/db/init/144_fix_released_current_version_status.sql; do
  docker compose exec -T postgres sh -c 'exec psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < "$migration"
done
docker compose up -d --no-deps --build api web
```

Create the VP role and assign eligible VP reviewers to each relevant folder.
Reviewers also need Document Workflow, VP Approval and Approve permissions.
An active user with the VP role assigned to a folder receives Admin-level
access to that folder and its direct files. This is derived from the VP
assignment and does not replace independently granted permissions. Explicit
deny overrides still apply; access does not automatically extend to other
folders. Existing VP-stage documents need folder assignments before a VP can
see or act on them. Direct legacy submission/approval/rejection and bulk
approval/rejection no longer perform decisions; use Document Workflow. Bulk
download and delete remain available. Review any previously submitted legacy
documents without a workflow record separately; migration 144 does not create
approval records or infer missing decisions.

Full Access users with VP-stage visibility can monitor the entire VP Approval
queue and open its review details. The VP approval and correction decisions
remain limited to the folder's assigned VP reviewers with the necessary action
permissions. Monitoring-only items do not count as personal Dashboard approvals.

Assigned folder managers automatically receive access to view, download,
upload, update and delete files, and edit folder metadata. They cannot delete
or move that folder, manage its folder/file permissions or change reviewer
assignments unless they also have stronger access such as folder ownership,
an Admin grant, an assigned VP role or Full Access. Folder ownership transfer
continues to require Full Access. Explicit deny overrides can still restrict
the automatically allowed actions. These rules apply to existing assignments
after the API update and need no additional migration.

The folder Owner and assigned VP both receive an Admin-level permission
baseline for the assigned folder and its direct files. Both remain subject to
explicit deny overrides; an independent Full Access or global folder-access
role retains its own rules. Folder ownership transfer still requires Full
Access. Deploy this API/web update without an additional migration and test the
owner and VP permissions, including explicit denies, in staging.

### Recycle Bin verification

The purge change has not yet been verified against the affected PostgreSQL
records. Test it on a separate staging database and object store with disposable
data before using Empty Recycle Bin on production:

1. Delete a test document, permanently delete it from the Recycle Bin, and
   verify its database records and unshared stored file are removed.
2. Repeat with an evidence document and its version-cycle assignment. Verify
   the purge succeeds when all related records belong to the selected document.
3. Try to purge a document referenced by evidence outside the selection, and
   one with protected OCR or electronic signature records. Verify the operation
   reports the reason and leaves every selected item intact.
4. Test a version whose stored object is shared with a surviving version; the
   surviving document must remain downloadable.
5. If a purge fails, record the exact displayed message and corresponding API
   error log, including any PostgreSQL constraint name. The earlier screenshot
   alone does not identify the production failure's cause.

## Existing evidence ID inventory and renumbering (2026-11-29)

The evidence format is `SWS-E001-27-9001` / `SWS-E001-27-27001`.
The `27` comes from the cycle's configured Evidence ID year. Existing uploads
can be renumbered using the script below after migrations 140 and 141.
Use the same Compose files/project options as the running installation.

From the updated source on the Ubuntu host:

```bash
cd /opt/dms
set -e
for migration in \
  infra/db/init/140_audit_cycle_evidence_id_year.sql \
  infra/db/init/141_evidence_id_sequences.sql; do
  docker compose exec -T postgres sh -c 'exec psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < "$migration"
done

# Preview only: inventory all evidence folders, including empty folders,
# and list each existing file's old/proposed ID and eligibility.
docker compose exec -T postgres sh -c 'exec psql -P pager=off -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < scripts/renumber-evidence-ids.sql
```

Review `Review:` rows: missing cycles, multiple reporting years/standards,
missing versions, and evidence outside the controlled Procedures tree retain
their current IDs. Resolve assignments in the application before retrying.
Only the `Ready` rows are eligible for update. Already numbered files are skipped.
The preview does not reserve numbers; apply recomputes the plan under database
locks and may use later numbers if uploads occurred after the preview.

To apply, identify the active DMS account responsible for this change:

```bash
docker compose exec -T postgres sh -c 'exec psql -P pager=off -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "SELECT user_id, full_name, email FROM dms_users WHERE is_active ORDER BY full_name"'

# Replace the UUID below with that account's actual user_id.
actor_id='REPLACE-WITH-ACTIVE-DMS-USER-UUID'
docker compose exec -T postgres sh -c 'exec psql -P pager=off -v ON_ERROR_STOP=1 -v apply=true -v actor_id="$1" -U "$POSTGRES_USER" -d "$POSTGRES_DB"' sh "$actor_id" < scripts/renumber-evidence-ids.sql

docker compose up -d --no-deps --build api web

# Recheck: changed rows should now appear as Already numbered.
docker compose exec -T postgres sh -c 'exec psql -P pager=off -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < scripts/renumber-evidence-ids.sql
```

Apply commits document IDs, sequence reservations, and append-only audit entries
together. The previous/new IDs are recorded per document under
`DOCUMENT_ID_CHANGED`. File bytes, document UUIDs, versions, process links, and
task links are preserved. Historical evidence with multiple reporting years is
listed for manual review because its permanent document ID cannot encode more
than one year.

## Current target

- Host observed during the 2026-10-26 recovery: `192.168.2.190` (`dms-virtual-machine`). Confirm the current address before connecting.
- Application entry point during LAN validation: `http://<current-host-ip>:8888`
- PostgreSQL, Redis, MinIO, API, direct web, and the Traefik dashboard bind to host loopback only.
- The browser reaches OCR through authenticated `/api/ocr/` routes. The API and worker share a private Docker network. Check worker health on Ubuntu with `docker compose exec -T ocr-rag curl -fsS http://localhost:8000/health`.
- On the first deployment of the protected OCR service, the API rebuilds its search index from current stored files. Search coverage grows as indexing completes. The previous `/data/dms.db` remains in the OCR volume for investigation.
- The gateway is pinned to Traefik `3.6.12`. Older 3.1 releases negotiate an unsupported Docker API with Docker Engine 29, and 3.6.13 regressed the same provider behavior.

## Transfer artifacts

Create the artifacts while API, web, OCR, MinIO, and the gateway are stopped so the database and object-store snapshot describe the same application state:

- `postgres.dump`: PostgreSQL custom-format dump.
- `minio-data.tar.gz`: complete `dms_miniodata` volume.
- `ocr-data.tar.gz`: complete `dms_ocrdata` volume.
- `dms-images.tar`: exact Docker images used for the release.
- `dms-source.bundle`: Git source bundle for the committed release.
- `.env`: production secrets, transferred separately and stored with mode `0600`.
- `SHA256SUMS`: checksums verified before and after transfer.

Redis is intentionally not migrated because it contains transient cache/job state; durable Hangfire state is in PostgreSQL.

## Restore order

1. Verify every artifact checksum.
2. Load `dms-images.tar`.
3. Restore the MinIO and OCR archives into new, empty `dms_miniodata` and `dms_ocrdata` volumes.
4. Start PostgreSQL alone and restore `postgres.dump` with `--clean --if-exists --exit-on-error --no-owner --no-privileges`.
5. Start the complete Compose project without rebuilding the transferred images.
6. Wait for every health check and reconcile database counts with the source snapshot.
7. Validate login, folders, active files, hashes, previews, downloads, legacy history, OCR, upload, and an expendable create/delete lifecycle through the normal gateway.

## Production completion

The IP/port URL is for LAN validation. Before general use, put the gateway behind the company HTTPS endpoint, update `GOOGLE_CALENDAR_REDIRECT_URI` and `GOOGLE_FRONTEND_REDIRECT_URL`, and register the HTTPS callback with Google if those integrations are enabled. Do not expose ports 5432, 6379, 8000, 8080, 9000, 9001, or 8090 to the LAN.

For the remotely managed Cloudflare Tunnel, keep `CLOUDFLARE_TUNNEL_TOKEN` only in the mode-`0600` `.env`, start the `tunnel` profile, and route the public hostname to `http://traefik:80` on the Compose network. The connector uses outbound connections only; do not add a public host port for `cloudflared`.

## Rollback

Keep the source system and transfer artifacts intact until acceptance. Never allow users to write to both source and target. If target validation fails, stop the target stack and resume the source; if target use has already begun, take a fresh target snapshot before deciding which environment remains authoritative.

## Recovery backup disk incident (2026-10-26)

The live `/opt/dms` API container accumulated roughly 198 GB of `/tmp/dms-recovery-*.zip` files. PostgreSQL then reported `No space left on device` and entered a recovery loop. The source cause was the optional SMB copy reading a complete 6.8 GB ZIP into one byte array, followed by a cleanup path that only ran on success. Hangfire retried the failed backup every five minutes and could overlap earlier runs.

To recover disk space without touching `dms_pgdata` or `dms_miniodata`, stop and remove **only** the API container. Do not use `docker compose down -v`, `docker volume prune`, or delete anything in the PostgreSQL or MinIO volumes.

```bash
cd /opt/dms
docker compose stop -t 20 api
docker compose rm -f api
df -h /
docker compose ps postgres minio
```

Wait for PostgreSQL to become healthy. Before starting the old API image, pause its backup scheduler in the settings table. This changes only `Enabled`; it preserves the destination, credentials, and other schedule fields and prints no credentials.

```bash
docker compose exec -T postgres sh -c 'exec psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' <<'SQL'
UPDATE dms_app_settings
SET value = jsonb_set(value::jsonb, '{Enabled}', 'false'::jsonb)::text,
    updated_at = now()
WHERE key = 'scheduled_backup_config';
SELECT key, value::jsonb->>'Enabled' AS enabled
FROM dms_app_settings
WHERE key = 'scheduled_backup_config';
SQL
docker compose up -d --no-deps --no-build api
docker compose ps api postgres minio
```

The corrected API streams the SMB copy in 64 KB chunks, removes temporary archives in `finally`, serializes backup runs, clears orphaned temporary archives before a new run, checks space for the upload staging file and MinIO object while leaving a 10 GB disk reserve, and retains ZIPs by their embedded timestamp across frequencies. A mounted destination is copied through a `.partial` file and renamed only after completion. The code fix needs an API rebuild and container recreation; no SQL migration is needed for this fix.

Before enabling backups again, set **Synology copies to keep** and **Ubuntu copies to keep (MinIO)** separately in the updated GUI. At about 6.8 GB per backup, 30 local MinIO copies alone need about 204 GB, in addition to the live documents and temporary archive. Existing settings without the new local value keep their previous shared retention behavior until saved again. Verify the Synology mount is writable from the API container and run one manual backup; confirm the ZIP is present and readable on Synology, then check `df -h /` and `docker ps --size` before enabling the schedule.

The archive list in the DMS GUI reads MinIO only. It does not prove that the optional Synology copy succeeded. A manual run reports a warning if the external copy fails, and retention leaves older Synology archives untouched after such a failure. Check the mounted Synology directory and archive integrity separately after the first manual run.

Manual **Run Backup Now** now queues a durable Hangfire job and returns immediately. The browser polls its job status, and remembers the job ID across page navigation or reload. This avoids a 30-second browser timeout while a multi-gigabyte archive is built. The job records its result and external-copy warning in Hangfire storage; no new SQL migration is needed.
