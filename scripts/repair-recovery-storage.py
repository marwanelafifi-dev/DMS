"""Rotate storage credentials for the isolated January 1 DMS recovery on Ubuntu."""
import fcntl
import json
import os
import re
import secrets
import subprocess
import sys
import tempfile
from pathlib import Path
from urllib.parse import quote


BUCKET = "dms-documents"
BACKUP = "backups/scheduled/dms-recovery-weekly-20270101-070915.zip"
EXAMPLES = {"change_me_dev_only", "minioadmin"}
POLICY = {
    "Version": "2012-10-17",
    "Statement": [
        {"Effect": "Allow", "Action": [
            "s3:GetBucketLocation", "s3:ListBucket", "s3:ListBucketMultipartUploads",
        ], "Resource": [f"arn:aws:s3:::{BUCKET}"]},
        {"Effect": "Allow", "Action": [
            "s3:GetObject", "s3:PutObject", "s3:DeleteObject",
            "s3:AbortMultipartUpload", "s3:ListMultipartUploadParts",
        ], "Resource": [f"arn:aws:s3:::{BUCKET}/*"]},
    ],
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def call(args, *, data=None, label):
    # Compose config and the container inspection can contain credentials.
    result = subprocess.run(args, input=data, capture_output=True, text=True)
    if result.returncode:
        raise RuntimeError(f"{label} failed (exit {result.returncode}).")
    return result.stdout


def inspect(container):
    return json.loads(call(["docker", "inspect", container], label=f"Inspect {container}"))[0]


def compose_config(envfile):
    return json.loads(call(["docker", "compose", "--env-file", str(envfile),
                            "config", "--format", "json"], label="Resolve Compose configuration"))


def check_volume(config, container):
    mounts = [m for m in config["services"]["minio"]["volumes"] if m["target"] == "/data"]
    live = [m for m in container["Mounts"] if m["Destination"] == "/data"]
    require(len(mounts) == len(live) == 1 and mounts[0]["type"] == live[0]["Type"] == "volume"
            and config["volumes"][mounts[0]["source"]]["name"] == live[0]["Name"] == "dms_miniodata",
            "The running and configured MinIO data volumes must both be dms_miniodata.")
    image = config["services"]["minio"]["image"]
    image_id = call(["docker", "image", "inspect", "--format", "{{.Id}}", image], label="Inspect storage image")
    require(image_id.strip() == container["Image"], "The configured MinIO image differs from the running image.")


def prepare_env(envfile, config, old_secret):
    services = config["services"]
    storage = services["minio"]["environment"]
    api = services["api"]["environment"]
    if storage["MINIO_ROOT_PASSWORD"] not in EXAMPLES:
        # Resume after the environment was installed but a later step failed.
        require(re.fullmatch(r"dmsapp[0-9a-f]{12}", api.get("Minio__AccessKey", ""))
                and re.fullmatch(r"[0-9a-f]{40}", api.get("Minio__SecretKey", ""))
                and re.fullmatch(r"[0-9a-f]{40}", storage["MINIO_ROOT_PASSWORD"])
                and storage["MINIO_ROOT_PASSWORD"] != api["Minio__SecretKey"],
                "The effective configuration is outside this repair's scope.")
        return
    require(storage["MINIO_ROOT_PASSWORD"] == old_secret, "Configured and running storage credentials differ.")
    require(api.get("Minio__SecretKey") in EXAMPLES, "The API already has a different storage credential.")
    updates = {"MINIO_ROOT_PASSWORD": secrets.token_hex(20),
               "DMS_STORAGE_ACCESS_KEY": "dmsapp" + secrets.token_hex(6),
               "DMS_STORAGE_SECRET_KEY": secrets.token_hex(20)}
    original = envfile.read_bytes()
    lines = original.decode("utf-8").splitlines(keepends=True)
    with tempfile.NamedTemporaryFile("w", dir=".", prefix=".env-storage-", delete=False,
                                     encoding="utf-8") as tmp:
        pending = Path(tmp.name)
        for line in lines:
            name = re.match(r"^\s*(?:export\s+)?(\w+)\s*=", line)
            if not name or name[1] not in updates:
                tmp.write(line)
        tmp.write("\n" + "".join(f"{k}={v}\n" for k, v in updates.items()))
    try:
        # Compare the complete effective project. This catches overrides and unintended edits.
        storage["MINIO_ROOT_PASSWORD"] = updates["MINIO_ROOT_PASSWORD"]
        api["Minio__AccessKey"] = updates["DMS_STORAGE_ACCESS_KEY"]
        api["Minio__SecretKey"] = updates["DMS_STORAGE_SECRET_KEY"]
        require(compose_config(pending) == config, "Compose overrides conflict with the storage rotation.")
        with tempfile.NamedTemporaryFile("wb", dir=Path.home(), prefix="dms-before-storage-", delete=False) as saved:
            saved.write(original)
            print(f"Previous environment saved privately at {saved.name}", flush=True)
        os.replace(pending, envfile)
    finally:
        pending.unlink(missing_ok=True)


def main():
    os.umask(0o077)
    os.chdir("/opt/dms")
    lock = Path.home().joinpath(".dms-storage-repair.lock").open("a")
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    api_container = inspect("dms-api-1")
    labels = api_container["Config"]["Labels"]
    require(labels["com.docker.compose.project"] == "dms", "Unexpected Compose project.")
    os.environ["COMPOSE_PROJECT_NAME"] = "dms"
    os.environ["COMPOSE_FILE"] = labels["com.docker.compose.project.config_files"].replace(",", ":")
    for name in ("dms-traefik-1", "dms-cloudflared-1"):
        require(not inspect(name)["State"]["Running"], f"Keep {name} stopped during recovery.")
    envfile = Path(".env")
    config = compose_config(envfile)
    storage = config["services"]["minio"]["environment"]
    api = config["services"]["api"]["environment"]
    require(";Database=dms_recovered_20270101;Username=dms_runtime;" in api["ConnectionStrings__Default"],
            "The API is not configured for the January 1 recovery database.")
    minio = inspect("dms-minio-1")
    check_volume(config, minio)
    previous = dict(e.split("=", 1) for e in minio["Config"]["Env"] if "=" in e)
    require(previous["MINIO_ROOT_USER"] == storage["MINIO_ROOT_USER"], "Storage administrator identity changed.")
    if storage["MINIO_ROOT_PASSWORD"] in EXAMPLES:
        require(not api_container["State"]["Running"], "Stop the failing DMS API before rotating storage credentials.")
    prepare_env(envfile, config, previous["MINIO_ROOT_PASSWORD"])
    compose = ["docker", "compose", "--env-file", ".env"]
    print("Starting MinIO with the rotated root password on its existing volume.", flush=True)
    call([*compose, "up", "-d", "--no-deps", "--pull", "never", "--wait", "--wait-timeout", "180", "minio"],
         label="Start MinIO")
    active = inspect("dms-minio-1")
    check_volume(config, active)
    active_env = dict(e.split("=", 1) for e in active["Config"]["Env"] if "=" in e)
    require(active_env.get("MINIO_ROOT_PASSWORD") == storage["MINIO_ROOT_PASSWORD"],
            "MinIO has not loaded the rotated root password.")
    prefix = [*compose, "exec", "-T", "minio", "sh", "-ec"]
    # The shell receives the new app secret on stdin. Keep client state inside a private temporary directory.
    admin_script = """
        umask 077
        IFS= read -r user
        IFS= read -r secret
        export MC_CONFIG_DIR="$(mktemp -d)"
        trap 'rm -rf "$MC_CONFIG_DIR"' EXIT
        cat > "$MC_CONFIG_DIR/policy.json"
        export MC_HOST_dmsadmin="http://$1:$MINIO_ROOT_PASSWORD@127.0.0.1:9000"
        export MC_HOST_dmsapp="http://$user:$secret@127.0.0.1:9000"
        mc stat "dmsadmin/$2" >/dev/null
        mc admin policy create dmsadmin "$user" "$MC_CONFIG_DIR/policy.json" >/dev/null
        mc admin user add dmsadmin "$user" "$secret" >/dev/null
        if ! mc admin policy attach dmsadmin "$user" --user "$user" >/dev/null; then
            # Some mc releases report an already-attached policy as an error.
            mc admin user info --json dmsadmin "$user" > "$MC_CONFIG_DIR/user.json"
            grep -Eq '"policyName"[[:space:]]*:[[:space:]]*"'"$user"'"' "$MC_CONFIG_DIR/user.json"
        fi
        mc stat "dmsapp/$2" >/dev/null
    """
    print("Provisioning the bucket account and checking the January 1 backup object.", flush=True)
    call([*prefix, admin_script, "sh", quote(storage["MINIO_ROOT_USER"], safe=""), f"{BUCKET}/{BACKUP}"],
         data=api["Minio__AccessKey"] + "\n" + api["Minio__SecretKey"] + "\n" + json.dumps(POLICY),
         label="Provision or verify the DMS bucket account")
    print("Storage check passed. Starting the patched API.", flush=True)
    call([*compose, "up", "-d", "--no-deps", "--pull", "never", "--wait", "--wait-timeout", "180", "api"],
         label="Start API")
    print("MinIO and API passed their health checks. Public ingress remains stopped.")


if __name__ == "__main__":
    try:
        main()
    except (KeyError, OSError, ValueError, RuntimeError) as exc:
        sys.exit(f"Storage repair stopped: {exc}")
