#!/usr/bin/env bash
# Restores a backup into a new, isolated database and compares row counts with the source. It never writes to the source.
# Usage: PGDATABASE=logicmaple BACKUP_PASSPHRASE_FILE=/secure/pass infra/restore-rehearsal.sh backup.dump.gpg restore_check
set -euo pipefail
: "${PGDATABASE:?}" "${BACKUP_PASSPHRASE_FILE:?}"
file=${1:?backup file}
target=${2:?new database name}
[[ $target =~ ^[a-z0-9_]+$ && $target != "$PGDATABASE" ]] || { echo "Choose a new database name." >&2; exit 2; }
counts() {
  psql -X -At -v ON_ERROR_STOP=1 -d "$1" <<'SQL'
SELECT format('SELECT %L, count(*) FROM %I.%I', schemaname || '.' || tablename, schemaname, tablename)
FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema') ORDER BY 1
\gexec
SQL
}
createdb "$target"   # fails if it already exists, so nothing is overwritten
gpg --batch --quiet --pinentry-mode loopback --passphrase-file "$BACKUP_PASSPHRASE_FILE" --decrypt "$file" |
  pg_restore --exit-on-error --no-owner --no-privileges --dbname="$target"
if diff <(counts "$PGDATABASE") <(counts "$target"); then
  echo "Restore verified: $(counts "$target" | wc -l) tables match. Drop '$target' when finished."
else
  echo "Row counts differ." >&2
  exit 1
fi
