"""Rotate the deployed DMS PostgreSQL owner's password without restarting the database."""
import fcntl
import json
import os
import re
import secrets
import subprocess
import sys
import tempfile
from pathlib import Path


def run(args, step, data=None):
    result = subprocess.run(args, input=data, text=True, capture_output=True)
    if result.returncode:
        raise RuntimeError(f"{step} failed (exit {result.returncode}).")
    return result.stdout


def config(path):
    return json.loads(run(["docker", "compose", "--env-file", str(path), "config", "--format", "json"],
                          "Read resolved Compose configuration"))


def rotate():
    os.umask(0o077)
    envfile = Path("/opt/dms/.env")
    os.chdir(envfile.parent)
    state_dir = Path.home() / ".dms-db-owner-rotation"
    state_dir.mkdir(mode=0o700, exist_ok=True)
    with (state_dir / "lock").open("a") as lock, tempfile.TemporaryDirectory(dir=envfile.parent) as scratch:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        labels = json.loads(run(["docker", "inspect", "--format", "{{json .Config.Labels}}", "dms-api-1"],
                                "Identify running deployment"))
        if labels.get("com.docker.compose.project") != "dms":
            raise ValueError("Unexpected Compose project.")
        os.environ["COMPOSE_PROJECT_NAME"] = "dms"
        os.environ["COMPOSE_FILE"] = labels["com.docker.compose.project.config_files"].replace(",", ":")
        original = envfile.read_bytes()
        expected = config(envfile)
        pg = expected["services"]["postgres"]["environment"]
        database = "dms_recovered_20270101"
        connection = expected["services"]["api"]["environment"]["ConnectionStrings__Default"]
        if pg["POSTGRES_USER"] != "dms_app" or f";Database={database};Username=dms_runtime;" not in connection:
            raise ValueError("Expected the recovered DMS database and separate runtime login.")
        pending = state_dir / "pending"
        resuming = pending.exists()
        if not resuming:
            with pending.open("x") as out:
                out.write(secrets.token_hex(32))
                out.flush()
                os.fsync(out.fileno())
        password = pending.read_text()
        if not re.fullmatch(r"[0-9a-f]{64}", password):
            raise ValueError("Unexpected pending password file; inspect its permissions and provenance privately.")

        # Keep all other dotenv assignments intact, including the runtime and MinIO credentials.
        assignment = re.compile(r"^[ \t]*(?:export[ \t]+)?POSTGRES_PASSWORD[ \t]*=")
        lines = original.decode("utf-8").splitlines(keepends=True)
        candidate = Path(scratch) / "candidate.env"
        candidate.write_text("".join(line for line in lines if not assignment.match(line))
                             + f"\nPOSTGRES_PASSWORD={password}\n", encoding="utf-8")
        previous_password = pg["POSTGRES_PASSWORD"]
        pg["POSTGRES_PASSWORD"] = password
        if expected != config(candidate) or envfile.read_bytes() != original:
            raise ValueError("A deployment override or concurrent change prevents updating only the owner password.")

        psql = ["docker", "exec", "-i", "dms-postgres-1", "sh", "-ec"]
        change = [*psql, 'IFS= read -r PGPASSWORD; export PGPASSWORD PGOPTIONS="-c password_encryption=scram-sha-256"; '
                  'exec psql -X -w -v ON_ERROR_STOP=1 -U dms_app -d postgres -c "\\password dms_app"']
        try:
            run(change, "Update the PostgreSQL owner password", f"{previous_password}\n{password}\n{password}\n")
        except RuntimeError:
            if not resuming:
                raise
            # A previous attempt may have changed the database before installing the environment.
            run(change, "Resume the PostgreSQL owner password update", (password + "\n") * 3)
        check = run([*psql, 'IFS= read -r PGPASSWORD; export PGPASSWORD; '
                     'exec psql -XAtqw -v ON_ERROR_STOP=1 -h postgres -U dms_app -d "$1" -c "SELECT current_user"',
                     "sh", database], "Verify the new owner login over TCP", password + "\n")
        if check.strip() != "dms_app" or envfile.read_bytes() != original:
            raise RuntimeError("Password changed; .env activation is pending. Rerun after checking the deployment.")
        os.replace(candidate, envfile)
        pending.unlink()
        print("Owner password rotated and TCP login verified. Active .env updated; API runtime login preserved.")


if __name__ == "__main__":
    try:
        rotate()
    except (OSError, ValueError, RuntimeError, KeyError) as error:
        sys.exit(f"Owner rotation stopped: {error}")
