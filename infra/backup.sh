#!/usr/bin/env bash
# Encrypted logical backup. Connection comes from the PG* environment variables.
# Usage: PGDATABASE=logicmaple BACKUP_PASSPHRASE_FILE=/secure/pass infra/backup.sh out.dump.gpg
set -euo pipefail
: "${PGDATABASE:?}" "${BACKUP_PASSPHRASE_FILE:?}"
out=${1:?output file}
umask 077
pg_dump --format=custom --no-owner --no-privileges |
  gpg --batch --yes --pinentry-mode loopback --passphrase-file "$BACKUP_PASSPHRASE_FILE" --symmetric --cipher-algo AES256 --output "$out.partial"
mv "$out.partial" "$out"
