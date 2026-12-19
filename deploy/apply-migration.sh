#!/usr/bin/env bash

# Source this file from a shell that defines psql_q with ON_ERROR_STOP enabled.
# Pass the SQL path, migration version and checksum of the original file, before filtering.
apply_migration() {
  local f="$1" version="$2" sum="$3"
  # PostgreSQL must commit new enum values before a constraint can use them.
  # These standalone additions can safely be replayed even after an interruption.
  local enum_pattern="^[[:space:]]*ALTER TYPE [a-z_][a-z0-9_]* ADD VALUE (IF NOT EXISTS )?'[a-z_][a-z0-9_]*';[[:space:]]*$"
  local enum_additions
  enum_additions="$(sed -nE "/$enum_pattern/p" "$f" | sed "s/ ADD VALUE '/ ADD VALUE IF NOT EXISTS '/")"
  if [ -n "$enum_additions" ]; then
    printf '%s\n' "$enum_additions" | psql_q
  fi

  # Preserve historical checksums. The outer transaction replaces standalone
  # SQL transaction markers and also commits the ledger entry.
  {
    printf 'BEGIN;\n'
    sed -E "/$enum_pattern/d; /^[[:space:]]*(BEGIN|COMMIT);[[:space:]]*$/d" "$f" || exit 1
    printf "\nINSERT INTO schema_migration (version, checksum, duration_ms) VALUES ('%s', '%s', GREATEST(0, floor(EXTRACT(EPOCH FROM (clock_timestamp() - transaction_timestamp())) * 1000))::integer);\nCOMMIT;\n" "$version" "$sum"
  } | psql_q
}
