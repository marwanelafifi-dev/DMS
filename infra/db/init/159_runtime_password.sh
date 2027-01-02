#!/bin/sh
# Invoked by postgres init on a fresh cluster or over stdin on an existing deployment.
(
    set -eu
    if [ -z "${DMS_API_DB_PASSWORD:-}" ]; then
        IFS= read -r DMS_API_DB_PASSWORD
    fi
    if [ "${#DMS_API_DB_PASSWORD}" -lt 32 ]; then
        echo "A runtime database password of at least 32 characters is required." >&2
        exit 1
    fi
    printf '%s\n%s\n' "$DMS_API_DB_PASSWORD" "$DMS_API_DB_PASSWORD" |
        psql -X -q -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c '\password dms_runtime'
)
