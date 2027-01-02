#!/usr/bin/env bash
# Run from the Compose project on the verified Ubuntu host. Creates only a new candidate DB and a private env file.
set -euo pipefail
umask 077
source_db=dms_check_20270101
candidate=dms_recovered_20270101
directory=$(mktemp -d "$HOME/dms-recovery.XXXXXXXX")
api_env="$directory/candidate.env"
[[ -r .env && -r infra/db/init/158_runtime_role.sql ]]
counts=$(docker compose exec -T postgres sh -c 'exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$1"' sh "$source_db" <<'SQL'
SELECT (SELECT count(*) FROM dms_users), (SELECT count(*) FROM dms_page_access_roles),
       (SELECT count(*) FROM dms_documents), (SELECT count(*) FROM dms_document_versions);
SQL
)
[[ "$counts" == '194|7|995|1155' ]] || { echo "Unexpected source counts. Stopped." >&2; exit 1; }
# Fail if the named destination already exists. Preserve any earlier candidate.
docker compose exec -T postgres sh -c 'exec createdb -U "$POSTGRES_USER" -T "$1" "$2"' sh "$source_db" "$candidate"
for migration in 157_session_security.sql 158_runtime_role.sql; do
    docker compose exec -T postgres sh -c 'exec psql -X -q -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$1"' sh "$candidate" < "infra/db/init/$migration"
done
docker compose exec -T postgres sh -c 'exec psql -X -q -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$1"' sh "$candidate" < scripts/prepare-recovery-hangfire.sql
# This incident's old app connects as POSTGRES_USER. Refuse to rotate an already configured runtime password.
has_password=$(docker compose exec -T postgres sh -c 'exec psql -XAtq -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' <<'SQL'
SELECT rolpassword IS NOT NULL FROM pg_authid WHERE rolname = 'dms_runtime';
SQL
)
[[ "$has_password" == f ]] || { echo "dms_runtime already has a password. Preserve it and coordinate the cutover manually." >&2; exit 1; }
runtime_password=$(openssl rand -hex 32)
# Copy existing service settings and replace only the incident-specific overrides. Never print keys.
python3 - "$api_env" "$candidate" 3<<<"$runtime_password" <<'PY'
import os, re, secrets, sys
from pathlib import Path
updates = {"JWT_SECRET": secrets.token_hex(48), "DMS_API_DB_PASSWORD": os.fdopen(3).read().strip(),
           "DMS_API_DB_NAME": sys.argv[2], "DMS_ALLOW_BACKUP_DOWNLOADS": "false",
           "DMS_ALLOW_BULK_CLEAR": "false", "DMS_ALLOW_BACKUP_DESTINATION_CHANGES": "false"}
lines = Path(".env").read_text().splitlines()
with Path(sys.argv[1]).open("x") as output:
    for line in lines:
        match = re.match(r"^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)\s*=", line)
        if not match or match[1] not in updates:
            print(line, file=output)
    for key, value in updates.items():
        print(key + "=" + value, file=output)
PY
printf '%s\n' "$runtime_password" | docker compose exec -T postgres env -u DMS_API_DB_PASSWORD sh /docker-entrypoint-initdb.d/159_runtime_password.sh
unset runtime_password
printf 'Candidate prepared. Private Compose environment: %s\n' "$api_env"
