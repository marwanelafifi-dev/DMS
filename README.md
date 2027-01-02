# Enterprise DMS v7.4

On-premises Document Management System (QMS + ISMS) for ISO 9001:2015 / ISO 27001:2022 compliance.
See [docs/PRD.md](docs/PRD.md) for requirements and [docs/DEV_PLAN.md](docs/DEV_PLAN.md) for architecture and roadmap.
See [docs/UBUNTU_DEPLOYMENT.md](docs/UBUNTU_DEPLOYMENT.md) for the controlled Ubuntu transfer and rollback procedure.

## Monorepo layout

```
DMS/
├── docker-compose.yml     # portable stack (Windows local → Ubuntu unchanged)
├── .env.example           # copy to .env
├── api/                   # .NET 8 Web API — auth, RBAC, workflows, vault
├── ocr-rag/               # Python FastAPI sidecar — OCR + local RAG
├── web/                   # React + TypeScript (Vite) frontend
├── infra/db/init/         # Postgres init SQL (WORM roles, schema)
└── docs/                  # PRD + development plan
```

## Services

| Service   | Purpose                     | Local URL                    |
| :-------- | :-------------------------- | :--------------------------- |
| web       | Frontend (nginx)            | http://localhost:5173        |
| api       | .NET 8 API                  | http://localhost:8080/health |
| ocr-rag   | Private document parser    | `/api/ocr/status` (DMS session required) |
| postgres  | Database                    | localhost:5432               |
| minio     | Object storage + console    | http://localhost:9001        |
| redis     | Cache / job state           | localhost:6379               |

## Prerequisites

- Docker Desktop with the **WSL2 backend** working (needs CPU virtualization enabled in BIOS
  and the *Virtual Machine Platform* Windows feature). Verify with `wsl --status`.

## Run locally (Stage 1 — Windows)

```bash
cp .env.example .env      # set unique service credentials, including JWT_SECRET and DMS_API_DB_PASSWORD
docker compose up --build
```

Open http://localhost:5173 — the page shows the API health as a connectivity check.

### Upgrade an existing database volume

PostgreSQL runs `infra/db/init/*.sql` automatically only when the data volume is
empty. After pulling a new numbered migration, apply it once to an existing
volume. For example, the C-Doc approval tables are installed with:

```bash
docker compose exec -T postgres sh -c 'exec psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -f /docker-entrypoint-initdb.d/029_cdoc_approval_tables.sql'
```

### Run the local Docling parser directly

SQLite is included with Python. Check every parser dependency from the repository
root:

```bash
python -c "import sqlite3; from importlib.util import find_spec; print({name: bool(find_spec(name)) for name in ('docling', 'fastapi', 'uvicorn', 'multipart')}); print('sqlite3', sqlite3.sqlite_version)"
```

Install any missing Python packages:

```bash
python -m pip install --no-cache-dir docling fastapi uvicorn python-multipart
```

Docling downloads model artifacts on first use. To prepare the machine for
fully offline parsing, download them once while connected:

```bash
docling-tools models download
```

Then start the service from `ocr-rag/`:

```bash
uvicorn main:app --reload --port 8000
```

## Expose (Stage 2 — Ubuntu + Cloudflare Tunnel)

1. Copy the repo to the Ubuntu host, set `CLOUDFLARE_TUNNEL_TOKEN` in the uncommitted `.env` file, and keep that file at mode `0600`.
2. Pull and recreate only the pinned connector: `docker compose --profile tunnel pull cloudflared && docker compose --profile tunnel up -d --no-deps --force-recreate cloudflared`
3. Verify the running release: `docker compose --profile tunnel exec cloudflared cloudflared --version`

The same compose file runs unchanged; the pinned `cloudflared` container dials out to Cloudflare (no inbound ports). Configure the remotely managed tunnel's public hostname to use an origin reachable on the Compose network, normally `http://traefik:80`.

## Phase status

✅ **Phase 0** — Foundations complete (scaffold + Docker stack)
✅ **Phase 1** — Core API + RBAC + Audit logging complete
✅ **Phase 2 Backend** — Document checkout, approvals, tasks complete
✅ **Phase 2 Frontend** — Professional UI, multi-format viewer, state management complete

**Next:** Phase 3 — OCR integration + Workflow templates

For an existing installation recovering from the January restore incident, follow the [Ubuntu incident recovery procedure](docs/SECURITY_RECOVERY.md).
