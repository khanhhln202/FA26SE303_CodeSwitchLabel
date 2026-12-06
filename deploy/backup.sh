#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

COMPOSE=(docker compose -f deploy/docker-compose.prod.yml --env-file deploy/.env)
MINIO_VOLUME="codeswitchlabel_minio-data"
KEEP_BACKUPS=7
PG_USER="csl"
PG_DB="codeswitchlabel"

read_env() {
  sed -n "s/^$1=//p" deploy/.env | tail -1 | sed -e 's/^["'\'']//' -e 's/["'\'']$//'
}

fail() { printf 'Backup failed: %s\n' "$*" >&2; exit 1; }

[ -f deploy/.env ] || fail "deploy/.env is missing."
BACKUP_DIR="${BACKUP_DIR:-$(read_env BACKUP_DIR)}"
[ -n "$BACKUP_DIR" ] || fail "Set BACKUP_DIR in deploy/.env."
[ -d "$BACKUP_DIR" ] && [ -w "$BACKUP_DIR" ] || fail "BACKUP_DIR must exist and be writable: $BACKUP_DIR"

BACKUP_FS="$(findmnt -n -T "$BACKUP_DIR" -o FSTYPE 2>/dev/null || true)"
case "$BACKUP_FS" in
  nfs*|cifs|fuse*) ;;
  *) fail "BACKUP_DIR must be an off-host NFS/CIFS/FUSE mount; found '$BACKUP_FS'." ;;
esac

for service in csl-api csl-minio csl-postgres; do
  running="$(docker inspect -f '{{.State.Running}}' "$service" 2>/dev/null || true)"
  [ "$running" = true ] || fail "$service must be running before the backup starts."
done

docker exec csl-postgres pg_isready -U "$PG_USER" -d "$PG_DB" >/dev/null \
  || fail "PostgreSQL is not ready."
docker volume inspect "$MINIO_VOLUME" >/dev/null \
  || fail "MinIO volume $MINIO_VOLUME is missing."

STAMP="$(date +%F-%H%M%S)-$$"
STAGE_DIR="$(mktemp -d "$BACKUP_DIR/.csl-backup.XXXXXX")"
API_STOPPED=0
MINIO_STOPPED=0

cleanup() {
  local status=$?
  trap - EXIT
  set +e
  if [ "$MINIO_STOPPED" -eq 1 ]; then
    "${COMPOSE[@]}" start minio >/dev/null || { printf 'Could not restart MinIO.\n' >&2; status=1; }
  fi
  if [ "$API_STOPPED" -eq 1 ]; then
    "${COMPOSE[@]}" start api >/dev/null || { printf 'Could not restart the API.\n' >&2; status=1; }
  fi
  rm -rf -- "$STAGE_DIR" || status=1
  exit "$status"
}
trap cleanup EXIT

# Stop writes so the database dump and MinIO volume describe the same state.
API_STOPPED=1
"${COMPOSE[@]}" stop api >/dev/null
MINIO_STOPPED=1
"${COMPOSE[@]}" stop minio >/dev/null

docker exec csl-postgres pg_dump --clean --if-exists -U "$PG_USER" "$PG_DB" \
  | gzip > "$STAGE_DIR/backup-$STAMP.sql.gz"
gzip -t "$STAGE_DIR/backup-$STAMP.sql.gz"
[ -s "$STAGE_DIR/backup-$STAMP.sql.gz" ] || fail "Database backup is empty."

docker run --rm \
  -v "$MINIO_VOLUME":/data:ro \
  -v "$STAGE_DIR":/backup \
  alpine tar czf "/backup/minio-$STAMP.tgz" -C /data . >/dev/null
tar -tzf "$STAGE_DIR/minio-$STAMP.tgz" >/dev/null
[ -s "$STAGE_DIR/minio-$STAMP.tgz" ] || fail "MinIO backup is empty."

mv "$STAGE_DIR/backup-$STAMP.sql.gz" "$BACKUP_DIR/backup-$STAMP.sql.gz"
mv "$STAGE_DIR/minio-$STAMP.tgz" "$BACKUP_DIR/minio-$STAMP.tgz"

mapfile -t old_backups < <(
  find "$BACKUP_DIR" -maxdepth 1 -type f -name 'backup-*.sql.gz' -printf '%f\n' \
    | sort -r | tail -n +$((KEEP_BACKUPS + 1))
)
for file in "${old_backups[@]}"; do
  stamp="${file#backup-}"
  stamp="${stamp%.sql.gz}"
  rm -f -- "$BACKUP_DIR/backup-$stamp.sql.gz" "$BACKUP_DIR/minio-$stamp.tgz"
done

printf 'Backup saved: backup-%s.sql.gz and minio-%s.tgz (kept %s sets).\n' \
  "$STAMP" "$STAMP" "$KEEP_BACKUPS"
