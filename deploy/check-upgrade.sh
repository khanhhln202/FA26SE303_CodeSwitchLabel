#!/usr/bin/env bash
set -euo pipefail

source deploy/apply-migration.sh
scratch=$(mktemp -d)
postgres=
minio=
api_pid=
cleanup() {
  if [ -n "$api_pid" ]; then
    kill "$api_pid" 2>/dev/null || true
    wait "$api_pid" 2>/dev/null || true
  fi
  if [ -n "$minio" ]; then docker rm -f "$minio" >/dev/null; fi
  if [ -n "$postgres" ]; then docker rm -f "$postgres" >/dev/null; fi
  rm -f "$scratch/schema.sql" "$scratch/api.log"
  rmdir "$scratch"
}
trap cleanup EXIT

git show "${1:?Pass the previous release commit}:docs/FA26SE303_CodeSwitchLabel.sql" > "$scratch/schema.sql"
baseline=$(awk '/^-- BASELINE:/ { print $3; exit }' "$scratch/schema.sql")
[[ "$baseline" =~ ^V[0-9]+$ ]]
echo "Testing upgrade from $baseline at $1"

postgres=$(docker run --rm -d -p 127.0.0.1::5432 -e POSTGRES_PASSWORD=upgrade-test -e POSTGRES_DB=csl_upgrade postgres:16-alpine)
psql_q() { docker exec -i "$postgres" psql -U postgres -d csl_upgrade -v ON_ERROR_STOP=1 -qtAX "$@"; }
for ((attempt = 0; attempt < 60; attempt++)); do
  if docker exec "$postgres" pg_isready -h 127.0.0.1 -U postgres -d csl_upgrade >/dev/null; then break; fi
  sleep 1
done
psql_q < "$scratch/schema.sql"
psql_q <<'SQL'
CREATE TABLE schema_migration (
    version text PRIMARY KEY, checksum text NOT NULL,
    applied_at timestamptz NOT NULL DEFAULT now(), duration_ms integer NOT NULL
);
INSERT INTO app_user (role_id, full_name, email, password_hash)
SELECT role_id, 'Upgrade sample speaker', 'upgrade-speaker@test.local', '!test-account'
FROM role WHERE role_name = 'speaker';
INSERT INTO user_consent (user_id, version, accepted_at)
SELECT u.user_id, c.version, now() FROM app_user u CROSS JOIN consent_document c
WHERE u.email = 'upgrade-speaker@test.local' AND c.is_active;
INSERT INTO source_video (youtube_url, youtube_video_id, submitted_by, status)
SELECT 'https://www.youtube.com/watch?v=upgrade0001', 'upgrade0001', user_id, 'ready_for_transcript_review'
FROM app_user WHERE email = 'upgrade-speaker@test.local';
SQL

# The last V91 snapshot already included the V92 check. Reconstruct the
# pre-migration fixture in this disposable database so V92 still runs in full.
if [[ "$baseline" == V91 ]] && grep -q 'CONSTRAINT ck_review_rounds_minimum' "$scratch/schema.sql"; then
  psql_q -c 'ALTER TABLE system_config DROP CONSTRAINT ck_review_rounds_minimum;'
fi

# Simulate a V71 ledger entry on a database missing the warehouse columns.
if [[ "$baseline" == V71 ]]; then
  psql_q -c 'ALTER TABLE wave DROP COLUMN IF EXISTS merged_into_wave_id; ALTER TABLE task DROP COLUMN IF EXISTS warehouse_wave_only;'
fi

mapfile -t files < <(printf '%s\n' migrations/V*.sql | sort -V)
for file in "${files[@]}"; do
  name=${file##*/}
  case "$name" in *__verify_*) continue ;; esac
  version=${name%%__*}
  [[ "$version" =~ ^V[0-9]+$ ]]
  if (( ${version#V} <= ${baseline#V} )); then continue; fi
  echo "Applying $name"
  checksum=$(sha256sum "$file" | cut -d ' ' -f 1)
  apply_migration "$file" "$version" "$checksum"
done

[[ $(psql_q -c "SELECT count(*) FROM source_video v JOIN user_consent c ON c.user_id = v.submitted_by WHERE v.youtube_video_id = 'upgrade0001'") == 1 ]]
psql_q -c 'SELECT merged_into_wave_id FROM wave LIMIT 0; SELECT warehouse_wave_only FROM task LIMIT 0;'
port=$(docker port "$postgres" 5432/tcp | cut -d : -f 2)
minio_image=$(awk '/image: .*\/minio:/ { print $2; exit }' deploy/docker-compose.prod.yml)
minio=$(MSYS_NO_PATHCONV=1 docker run --rm -d -p 127.0.0.1::9000 \
  -e MINIO_ROOT_USER=upgrade-test -e MINIO_ROOT_PASSWORD=upgrade-test "$minio_image" server /data)
storage_port=$(docker port "$minio" 9000/tcp | cut -d : -f 2)
for ((attempt = 0; attempt < 30; attempt++)); do
  if curl -fs "http://127.0.0.1:$storage_port/minio/health/ready"; then break; fi
  sleep 1
done
(
  cd backend/src/CodeSwitchLabel.Api
  export ASPNETCORE_ENVIRONMENT=Production DOTNET_ENVIRONMENT=Production
  export ASPNETCORE_URLS=http://127.0.0.1:0
  export ConnectionStrings__Postgres="Host=127.0.0.1;Port=$port;Database=csl_upgrade;Username=postgres;Password=upgrade-test"
  export Jwt__Key=upgrade-test-signing-key-only-used-in-ci
  export ObjectStorage__ServiceUrl="http://127.0.0.1:$storage_port"
  export ObjectStorage__AccessKey=upgrade-test ObjectStorage__SecretKey=upgrade-test
  exec dotnet bin/Release/net10.0/CodeSwitchLabel.Api.dll
) > "$scratch/api.log" 2>&1 &
api_pid=$!
for ((attempt = 0; attempt < 30; attempt++)); do
  url=$(sed -n 's/.*Now listening on: \(http:\/\/127\.0\.0\.1:[0-9]*\).*/\1/p' "$scratch/api.log")
  if [ -n "$url" ] && curl -fs "$url/ready"; then exit 0; fi
  if ! kill -0 "$api_pid" 2>/dev/null; then break; fi
  sleep 1
done
cat "$scratch/api.log"
exit 1
