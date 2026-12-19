#!/bin/sh
set -eu
[ "$APP_ENV" = Development ] || { echo "Development only" >&2; exit 2; }
case "${1:-}" in
  seed) sql="INSERT INTO local_ops.probe VALUES (1,'synthetic') ON CONFLICT DO NOTHING";;
  reset) sql="DELETE FROM local_ops.probe WHERE id=1 AND label='synthetic'";;
  *) echo 'Expected seed or reset' >&2; exit 2;;
esac
exec psql -X -v ON_ERROR_STOP=1 -h postgres -U logicmaple -d logicmaple_dev -c "$sql"
