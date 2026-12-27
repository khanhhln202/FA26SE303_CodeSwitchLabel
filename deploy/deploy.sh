#!/usr/bin/env bash
# =============================================================================
# Cập nhật API đang chạy trên máy chủ — dùng thay cho quy trình gõ tay trong
# deploy/README.md. Chạy từ thư mục gốc của repo trên máy chủ:
#
#     ./deploy/deploy.sh
#
# Thứ tự: kiểm tra trước -> kéo code -> nếu có migration mới thì dựng image,
# dừng API -> áp migration -> dựng lại container -> kiểm tra.
#
# MIGRATION VÀ API KHÔNG CHẠY CÙNG LÚC: migration xoá cột/đổi kiểu (như V27 bỏ
# enum script_domain) làm code cũ hỏng ngay khi commit. Vì vậy khi có file
# migration mới, script dựng image trước (API cũ vẫn phục vụ), dừng API, rồi
# mới áp migration. Không cần viết migration theo kiểu expand/contract qua
# nhiều lần deploy; đổi lại có downtime ngắn mỗi lần có migration.
#
# Script không tự hoàn tác migration đã commit. Nếu migration lỗi sau khi đã
# đổi schema, sửa tiến lên bằng migration khác trước khi chạy lại API cũ.
# =============================================================================

set -euo pipefail

if [ -n "${BASH_SOURCE[0]:-}" ]; then
  ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
else
  ROOT="$(git rev-parse --show-toplevel)"
fi
cd "$ROOT"

COMPOSE=(docker compose -f deploy/docker-compose.prod.yml --env-file deploy/.env)
MIGRATIONS_DIR="migrations"
# Lược đồ hợp nhất mà postgres nạp khi volume còn rỗng (xem
# docker-compose.prod.yml). Dòng "-- BASELINE: V<số>" trong file đó nói nó đã gộp
# migration tới đâu.
SCHEMA_DUMP="docs/FA26SE303_CodeSwitchLabel.sql"
# Cho phep chinh: may B2s dung yeu co the can lau hon khi vua build xong.
#   HEALTH_MAX_TRIES=120 HEALTH_INTERVAL=5 ./deploy/deploy.sh
HEALTH_MAX_TRIES="${HEALTH_MAX_TRIES:-60}"
HEALTH_INTERVAL="${HEALTH_INTERVAL:-2}"
PG_USER="csl"
PG_DB="codeswitchlabel"
PG_VOLUME="codeswitchlabel_pg-data"

say()  { printf '\n\033[1;34m==> %s\033[0m\n' "$*"; }
warn() { printf '\033[1;33m[CANH BAO] %s\033[0m\n' "$*" >&2; }

# .env is data, not shell code. Read only the requested value.
read_env() {
  sed -n "s/^$1=//p" deploy/.env | tail -1 | sed -e 's/^["'\'']//' -e 's/["'\'']$//'
}

# Hướng dẫn chẩn đoán khi deploy lỗi. Migration đã commit cần được sửa tiến.
print_failure_guidance() {
  cat >&2 <<GUIDANCE

--- Kiem tra thu cong ---

1. Loi LUC DANG CHAY API (container moi khong len):
     docker compose -f deploy/docker-compose.prod.yml --env-file deploy/.env logs --tail 100 api

2. Neu migration da commit ma API moi khong len: xem log migration va API,
   sua schema bang migration tiep theo. Khong lui rieng code ve ban cu vi schema
   co the da thay doi.

GUIDANCE
}

# API da dung nhung chua migration nao commit: luoc do van la ban cu, bat lai
# container cu la an toan. Khong dung toi database.
restart_old_api() {
  if [ "${API_STOPPED:-0}" = 1 ] && [ "${SCHEMA_CHANGED:-0}" -eq 0 ]; then
    warn "Chua migration nao commit — bat lai API cu."
    "${COMPOSE[@]}" start api >/dev/null 2>&1 \
      || warn "Khong bat lai duoc API cu. Xem muc 1 ben duoi."
  fi
}

# `die` tự thoát nên không kích hoạt trap ERR; in hướng dẫn lỗi tại đây.
die()  { printf '\033[1;31m[DUNG] %s\033[0m\n' "$*" >&2; restart_old_api; print_failure_guidance; exit 1; }

# Lỗi lệnh bất kỳ -> in hướng dẫn lỗi rồi dừng.
on_error() {
  local code=$?
  printf '\n\033[1;31m[LOI] Deploy dung giua chung (buoc %s).\033[0m\n' "${STEP:-?}" >&2
  restart_old_api
  print_failure_guidance
  exit "$code"
}
trap on_error ERR

# -----------------------------------------------------------------------------
# 1. KIỂM TRA TRƯỚC — thất bại ở đây thì chưa đụng gì cả
# -----------------------------------------------------------------------------
STEP="kiem tra"

[ -f deploy/.env ] || die "Khong thay deploy/.env. Copy tu deploy/.env.example va dien gia tri that."

command -v curl >/dev/null || die "May chu thieu curl."
docker compose version >/dev/null 2>&1 || die "May chu thieu docker compose (v2)."

# Service asr nap model bang cach doc ca khoi float16 1,5 GB roi moi nen xuong int8,
# nen co mot dinh RAM nhat thoi vuot tran container. Khong co swap thi dinh do lam
# container bi giet va AI duyet hong, trong khi luc chay on dinh lai thua bo nho.
if [ "$(awk '/^SwapTotal:/{print $2}' /proc/meminfo 2>/dev/null || echo 0)" -lt 1048576 ]; then
  warn "May chu co duoi 1 GB swap. Service asr se bi giet luc nap model.
     Tao swap:  sudo fallocate -l 4G /swapfile && sudo chmod 600 /swapfile \
                && sudo mkswap /swapfile && sudo swapon /swapfile"
fi

BRANCH="$(git rev-parse --abbrev-ref HEAD)"
[ "$BRANCH" = "main" ] || die "Dang o nhanh '$BRANCH', phai la 'main'. May chu chay code tu nhanh main (docs/FE-INTEGRATION.md)."

DIRTY="$(git status --porcelain --untracked-files=no)"
[ -z "$DIRTY" ] || die "Thu muc lam viec co file da sua chua commit:
$DIRTY
Commit hoac stash truoc khi deploy."

# Volume postgres mat nghia la co ai da chay 'down -v' -> du lieu da bay.
# Tuyet doi KHONG tu tao lai volume trong file nay.
docker volume inspect "$PG_VOLUME" >/dev/null 2>&1 \
  || die "Khong tim thay volume '$PG_VOLUME'. Database co the da bi xoá.
KHONG chay 'docker compose down -v' tren may chay that. Hay kiem tra volume truoc khi tiep tuc."

API_DOMAIN="$(read_env API_DOMAIN)"
[ -n "$API_DOMAIN" ] || die "deploy/.env khong co API_DOMAIN."
BASE_URL="https://$API_DOMAIN"

OLD_SHA="$(git rev-parse HEAD)"

say "Kiem tra OK — nhanh $BRANCH, commit $OLD_SHA, domain $API_DOMAIN"

# Cho postgres san sang truoc khi bat dau dung psql (ngay sau khoi dong may
# hoac vua restart container thi may con thong bao chua san).
STEP="doi database"
for _ in $(seq 1 30); do
  docker exec csl-postgres pg_isready -U "$PG_USER" -d "$PG_DB" >/dev/null 2>&1 && break
  sleep 1
done
docker exec csl-postgres pg_isready -U "$PG_USER" -d "$PG_DB" >/dev/null 2>&1 \
  || die "Postgres khong san sau 30 giay."

# -----------------------------------------------------------------------------
# 2. KÉO CODE
# -----------------------------------------------------------------------------
STEP="keo code"
if [ -n "${DEPLOY_SHA:-}" ]; then
  [[ "$DEPLOY_SHA" =~ ^[0-9a-f]{40}$ ]] || die "Invalid DEPLOY_SHA."
  git fetch origin main
  git merge-base --is-ancestor "$DEPLOY_SHA" FETCH_HEAD || die "DEPLOY_SHA is outside origin/main."
  if [ "$OLD_SHA" != "$DEPLOY_SHA" ] && git merge-base --is-ancestor "$DEPLOY_SHA" "$OLD_SHA"; then
    say "Skipping $DEPLOY_SHA because the checkout is newer."
    exit 0
  fi
  git merge --ff-only "$DEPLOY_SHA"
  [ "$(git rev-parse HEAD)" = "$DEPLOY_SHA" ] || die "Checkout does not match DEPLOY_SHA."
else
  say "git pull --ff-only"
  git pull --ff-only
fi
NEW_SHA="$(git rev-parse HEAD)"
[ "$NEW_SHA" != "$OLD_SHA" ] && say "Code moi: $OLD_SHA -> $NEW_SHA" || say "Khong co code moi."

# -----------------------------------------------------------------------------
# 3. MIGRATION — chỉ chạy file chưa có trong sổ schema_migration
#
# Khi có file mới: dựng image trước (API cũ vẫn phục vụ), dừng API rồi mới áp.
# -----------------------------------------------------------------------------
STEP="migration"

psql_q() { docker exec -i csl-postgres psql -U "$PG_USER" -d "$PG_DB" -v ON_ERROR_STOP=1 -qtAX "$@"; }

say "Chuan bi sổ schema_migration"
# Hỏi TRƯỚC khi tạo bảng: sổ chưa tồn tại nghĩa là deploy.sh chưa từng chạy trên
# database này.
LEDGER_EXISTED="$(psql_q -c "SELECT 1 FROM pg_class WHERE relname = 'schema_migration' AND relnamespace = 'public'::regnamespace")"

# -----------------------------------------------------------------------------
# 3b. GHI SỔ LẦN ĐẦU — máy chủ vừa dựng
#
# postgres nạp $SCHEMA_DUMP khi volume còn rỗng, nên database sinh ra đã có sẵn
# lược đồ hợp nhất — gồm mọi migration tới mốc BASELINE ghi trong chính file đó.
# Nhưng sổ schema_migration thì vẫn trống.
#
# Không ghi sổ ở đây thì lần deploy đầu coi mọi file V2..V<mốc> là chưa áp: nó DỪNG
# API rồi áp lại V2 lên lược đồ đã có đủ, vỡ ngay file đầu vì ON_ERROR_STOP=1 — và
# vỡ SAU KHI API đã tắt. Ghi sổ một lần ở đây để lần đầu chạy giống mọi lần sau.
#
# Checksum ghi vào sổ là sha256 thật của từng file, nên những lần deploy sau không
# bị cảnh báo "đã sửa sau khi áp" oan.
#
# Giả thiết duy nhất: database này sinh ra từ bản dump đang có trong repo — đúng
# với máy chủ vừa dựng. Nếu database được tạo từ một bản dump CŨ hơn rồi mới kéo
# code mới về, hãy tự ghi sổ tới đúng mốc của bản dump đó trước khi chạy script.
# -----------------------------------------------------------------------------
if [ -z "$LEDGER_EXISTED" ]; then
  [ -f "$SCHEMA_DUMP" ] || die "Khong thay $SCHEMA_DUMP nen khong biet luoc do dung o moc nao."

  # awk chu khong sed: khong can backslash nao, de doc hon.
  BASELINE="$(awk '/^-- BASELINE:/ { print $3; exit }' "$SCHEMA_DUMP")"
  [ -n "$BASELINE" ] || die "$SCHEMA_DUMP khong co dong '-- BASELINE: V<so>'.
Dong do noi luoc do hop nhat da gop migration toi file nao. Them vao roi chay lai."

  # A fresh dump carries its own version. Never infer an untracked DB version from the checkout.
  actual_baseline="$(psql_q -c "SELECT obj_description('public.background_job'::regclass, 'pg_class')")" ||
    die "Untracked database. Verify the installed schema and populate its migration ledger before deploying."
  [ "$actual_baseline" = "CodeSwitchLabel baseline $BASELINE" ] ||
    die "Database baseline does not match $BASELINE. Verify the installed schema first."

  # Duyệt trước, kiểm mốc có thật, RỒI mới ghi: die giữa vòng ghi sẽ để lại sổ
  # ghi dở — tệ hơn sổ trống.
  mapfile -t all_migration_files < <(printf '%s\n' "$MIGRATIONS_DIR"/V*.sql | sort -V)
  baseline_files=()
  BASELINE_FOUND=0
  for f in "${all_migration_files[@]}"; do
    [ -e "$f" ] || continue
    base="$(basename "$f")"
    case "$base" in *__verify_*) continue ;; esac
    baseline_files+=("$f")
    if [ "${base%%__*}" = "$BASELINE" ]; then BASELINE_FOUND=1; break; fi
  done

  [ "$BASELINE_FOUND" = 1 ] \
    || die "Khong co file migration nao ten $BASELINE trong $MIGRATIONS_DIR/.
Moc BASELINE trong $SCHEMA_DUMP tro vao mot file khong ton tai. Sua moc cho dung roi chay lai."

  say "Sổ trống -> database vừa sinh ra từ $SCHEMA_DUMP (đã gộp tới $BASELINE)"

  # Tạo bảng và ghi mốc trong cùng transaction để lần sau có thể thử lại.
  baseline_values=""
  for f in "${baseline_files[@]}"; do
    base="$(basename "$f")"
    sum="$(sha256sum "$f" | cut -d' ' -f1)"
    # duration_ms = 0: không chạy file nào, chỉ ghi nhận nó đã nằm trong lược đồ.
    baseline_values="$baseline_values${baseline_values:+, }('${base%%__*}', '$sum', 0)"
  done
  psql_q <<SQL
BEGIN;
CREATE TABLE schema_migration (
    version      TEXT PRIMARY KEY,
    checksum     TEXT        NOT NULL,
    applied_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
    duration_ms  INTEGER     NOT NULL
);
INSERT INTO schema_migration (version, checksum, duration_ms) VALUES $baseline_values;
COMMIT;
SQL

  say "Da ghi ${#baseline_files[@]} migration (toi $BASELINE) la DA AP. Khong chay lai file nao."
fi

# Tìm file chưa áp trước khi quyết định dừng API. File __verify_ là kiểm
# chứng, KHÔNG chạy lại.
pending_files=()
if [ -d "$MIGRATIONS_DIR" ]; then
  # Dung mang + for, KHONG `while read < <(...)`: psql trong vong lap doc stdin
  # va nuot mat danh sach file con lai (da lam sot V18/V19/V20 ngay 27-28/10).
  mapfile -t migration_files < <(printf '%s\n' "$MIGRATIONS_DIR"/V*.sql | sort -V)
  for f in "${migration_files[@]}"; do
    [ -e "$f" ] || continue
    base="$(basename "$f")"
    case "$base" in *__verify_*) continue ;; esac

    version="${base%%__*}"
    sum="$(sha256sum "$f" | cut -d' ' -f1)"

    row="$(psql_q -c "SELECT checksum FROM schema_migration WHERE version = '$version'")"
    if [ -n "$row" ]; then
      if [ "$row" != "$sum" ]; then
        die "Checksum mismatch for $version. Check the applied SQL and migration ledger before deployment."
      fi
      continue
    fi
    pending_files+=("$f")
  done
fi

# Script đang chạy là bản bash đã nạp TRƯỚC `git pull`. Nếu chính deploy.sh
# vừa đổi trong lần kéo này thì nó không chạy logic mới. Code mới đã nằm
# trên đĩa, nên dừng và yêu cầu chạy lại thay vì áp migration bằng logic cũ.
if [ -n "${BASH_SOURCE[0]:-}" ] && [ "${#pending_files[@]}" -gt 0 ] && [ "$NEW_SHA" != "$OLD_SHA" ] \
   && ! git diff --quiet "$OLD_SHA" "$NEW_SHA" -- deploy/deploy.sh; then
  warn "Lần kéo này vừa đổi deploy/deploy.sh vừa có migration mới."
  warn "Tiến trình bash đang chạy vẫn là bản CŨ (nạp trước git pull)."
  warn "Chạy lại ./deploy/deploy.sh để dùng logic mới — lúc đó migration mới được áp an toàn."
  exit 1
fi

source deploy/apply-migration.sh
if [ "${#pending_files[@]}" -gt 0 ]; then
  say "Có ${#pending_files[@]} migration mới -> dựng image, dừng API, rồi mới áp"

  STEP="dung image"
  # Dựng trước khi dừng: build hỏng thì API cũ vẫn đang phục vụ, chưa đụng gì.
  "${COMPOSE[@]}" build

  STEP="dung API"
  API_STOPPED=1
  "${COMPOSE[@]}" stop -t 30 api >/dev/null

  STEP="migration"
fi

SCHEMA_CHANGED=0
APPLIED_COUNT=0
for f in "${pending_files[@]}"; do
  base="$(basename "$f")"
  version="${base%%__*}"
  sum="$(sha256sum "$f" | cut -d' ' -f1)"

  say "Ap migration $version ($base)"
  [[ "$version" =~ ^V[0-9]+$ ]] || die "Invalid migration version: $base"
  if [ "$version" = V82 ]; then
    before_v82="$(psql_q < deploy/verify-v82.sql)"
    [ -n "$before_v82" ] || die "Empty V82 inventory before migration."
  fi
  apply_migration "$f" "$version" "$sum"
  SCHEMA_CHANGED=1
  if [ "$version" = V82 ]; then
    after_v82="$(psql_q < deploy/verify-v82.sql)"
    [ "$before_v82" = "$after_v82" ] || die "V82 data mismatch. Keep writers stopped and compare the backup."
    say "Verified V82 data before restarting workers."
  elif [ "$version" = V83 ]; then
    psql_q < deploy/verify-v83.sql
    say "Verified recording pairs before restarting workers."
  elif [ "$version" = V84 ]; then
    psql_q < deploy/verify-v84.sql
    say "Verified script lookup coverage before restarting workers."
  fi
  APPLIED_COUNT=$((APPLIED_COUNT + 1))
done
[ "$APPLIED_COUNT" -gt 0 ] && say "Da ap $APPLIED_COUNT migration." || say "Khong co migration moi."

# -----------------------------------------------------------------------------
# 5. DỰNG LẠI CONTAINER
# -----------------------------------------------------------------------------
STEP="dung container"
say "docker compose up -d --build"
"${COMPOSE[@]}" up -d --build

# -----------------------------------------------------------------------------
# 5b. NAP MODEL NHAN DANG GIONG NOI
#
# Service asr KHONG tu tai model khi co request phien am den — no tra 404. Phai goi
# POST /v1/models/{id} truoc. Buoc nay lam viec do, va lam idempotent: co roi thi bo qua.
# Khong co buoc nay thi moi lan volume asr-models mat la AI duyet hong lang le.
# -----------------------------------------------------------------------------
STEP="nap model ASR"

# Model phai nap la model cua dong tro VAO chinh container nay, khong phai ASR_MODEL.
#
# Tu khi dat dich vu ngoai lam duong chinh, ASR_MODEL la ten model ben nha cung cap
# (vi du openai/whisper-large-v3-turbo). Nap ten do vao speaches la tai nham mot bo
# trong so khac dinh dang roi hong — nhung cai hai that nam o cho khac: bo model that
# cua duong lui khong con ai kiem nua, nen volume asr-models mat la AI duyet hong lang
# le, dung thu buoc nay sinh ra de chan.
model_cua_container_asr() {
  case "$1" in http://asr:*|http://asr/*) printf '%s' "$2" ;; esac
}
ASR_MODEL_WANTED="$(
  model_cua_container_asr "$(read_env ASR_ENDPOINT)" "$(read_env ASR_MODEL)")"
[ -n "$ASR_MODEL_WANTED" ] || ASR_MODEL_WANTED="$(
  model_cua_container_asr "$(read_env ASR_FALLBACK_ENDPOINT)" "$(read_env ASR_FALLBACK_MODEL)")"

if [ -z "$ASR_MODEL_WANTED" ]; then
  say "Khong duong ASR nao tro vao container asr -> bo qua buoc nap model."
elif ! "${COMPOSE[@]}" ps --services --status running 2>/dev/null | grep -qx asr; then
  warn "Service asr khong chay -> bo qua buoc nap model. AI duyet se bao asr_failed."
else
  say "Kiem tra model $ASR_MODEL_WANTED (lan dau phai tai ~1,5 GB)"
  # Hong o day KHONG duoc lam do ca lan deploy: phan con lai cua he van chay duoc,
  # chi rieng AI duyet la chua dung duoc.
  if "${COMPOSE[@]}" exec -T asr python - "$ASR_MODEL_WANTED" <<'PY'
import json, sys, urllib.request
model = sys.argv[1]
base = "http://localhost:8000"
have = json.load(urllib.request.urlopen(base + "/v1/models", timeout=30))
if model in {m["id"] for m in have.get("data", [])}:
    print("Model da co san.")
    sys.exit(0)
print("Chua co, dang tai...")
urllib.request.urlopen(
    urllib.request.Request(base + "/v1/models/" + model, method="POST"), timeout=3600)
print("Tai xong.")
PY
  then
    say "Model ASR san sang."
  else
    warn "Nap model ASR that bai. He thong van chay, rieng AI duyet se bao asr_failed.
     Thu tay:  ${COMPOSE[*]} exec asr python -c \
       \"import urllib.request as u;u.urlopen(u.Request('http://localhost:8000/v1/models/$ASR_MODEL_WANTED',method='POST'),timeout=3600)\""
  fi
fi

# -----------------------------------------------------------------------------
# 6. KIỂM TRA — API phai tra /ready truoc khi coi la xong
# -----------------------------------------------------------------------------
STEP="kiem tra API"
say "Cho API san sang ( toi da $((HEALTH_MAX_TRIES * HEALTH_INTERVAL)) giay )"
ok=0
for i in $(seq 1 "$HEALTH_MAX_TRIES"); do
  if curl -fsS --max-time 5 "$BASE_URL/ready" >/dev/null 2>&1; then ok=1; break; fi
  sleep "$HEALTH_INTERVAL"
done
[ "$ok" -eq 1 ] || die "API khong san sang sau $((HEALTH_MAX_TRIES * HEALTH_INTERVAL)) giay. Kiem tra PostgreSQL, kho am thanh va log API."

say "Kiem tra dang nhap va doc du lieu"
SEED_PASSWORD="$(read_env SEED_PASSWORD)"
if [ -z "$SEED_PASSWORD" ]; then
  # Ban chay thật bo trong SEED_PASSWORD (deploy/README.md) -> khong co tai khoan mau
  # de thu. API da ket noi PostgreSQL va kho am thanh qua /ready.
  warn "SEED_PASSWORD rong -> bo qua buoc dang nhap. API tra /ready OK."
else
  # Mat khau truyen qua STDIN chu khong phai -d: trong truong doi so lenh thi
  # moi nguoi tren may deu thay duoc qua `ps aux`. Khong ghi ra log.
  # -w tach HTTP status ra dong cuoi: curl -f truoc day nuot mat status nen loi
  # 500 (API/DB) bi bao nham thanh sai SEED_PASSWORD.
  resp="$(printf '{"email":"admin@codeswitchlabel.local","password":"%s"}' "$SEED_PASSWORD" \
            | curl -sS --max-time 10 -H 'Content-Type: application/json' --data-binary @- \
                   -w '\n%{http_code}' "$BASE_URL/api/auth/login" 2>/dev/null || true)"
  code="${resp##*$'\n'}"
  body="${resp%$'\n'*}"
  token="$(printf '%s' "$body" | grep -o '"accessToken":"[^"]*"' | cut -d'"' -f4 || true)"
  [ -n "$token" ] || die "Dang nhap that bai (HTTP ${code:-?}). 401/400: kiem tra SEED_PASSWORD; 5xx: loi API/DB, xem 'logs api'."
  # Token cung truyen qua STDIN (curl -K -) de khong lo ra truong doi so lenh.
  # /api/auth/me chu khong phai /api/waves: route nay khong doi ten theo domain,
  # nen script dang chay (ban cu, nap truoc khi git pull) khong bao sai khi ten doi.
  printf 'header = "Authorization: Bearer %s"\n' "$token" \
    | curl -fsS --max-time 10 -K - "$BASE_URL/api/auth/me" >/dev/null \
    || die "GET /api/auth/me that bai."
fi

git rev-parse HEAD > deploy/.deployed-sha

trap - ERR
say "XONG — dang chay $NEW_SHA"
printf 'Kiem nhan nhanh:\n'
printf '  curl -s %s/ready\n' "$BASE_URL"
printf '  curl -s %s/swagger/v1/swagger.json | head -c 200\n' "$BASE_URL"
printf '  git -C %s diff HEAD~1 --stat backend/  # thay doi moi nhat\n' "$ROOT"
