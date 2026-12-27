#!/usr/bin/env bash
# One encrypted backup, then retention: the newest KEEP_DAILY daily files and KEEP_WEEKLY Sunday copies.
# Copy /backups off the host afterwards. A backup that stays on the same disk does not survive losing it.
set -euo pipefail
dir=${1:-/backups}
stamp=$(date -u +%Y%m%dT%H%M%SZ)
bash "${BACKUP_SCRIPT:-/infra/backup.sh}" "$dir/daily-$stamp.dump.gpg"
if [[ $(date -u +%u) == 7 ]]; then cp "$dir/daily-$stamp.dump.gpg" "$dir/weekly-$stamp.dump.gpg"; fi
prune() {
  # File names sort by time, so everything before the newest N is surplus.
  local files=("$dir/$1"-*.dump.gpg)
  [[ -e ${files[0]} ]] || return 0
  local surplus=$((${#files[@]} - $2))
  ((surplus > 0)) && rm -- "${files[@]:0:surplus}"
  return 0
}
prune daily "${KEEP_DAILY:-7}"
prune weekly "${KEEP_WEEKLY:-5}"
echo "daily-$stamp.dump.gpg"
