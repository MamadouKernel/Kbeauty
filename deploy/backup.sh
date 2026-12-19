#!/bin/sh
# Encrypted backup of everything that cannot be rebuilt (database, photos, identity documents), sent off the server with restic.
#   sudo sh deploy/backup.sh             (run every night by /etc/cron.d/keke-beauty)
# deploy/.env is NOT in the backup: it holds the keys that open it. Keep a copy elsewhere.
set -eu
cd "$(dirname "$0")"
umask 077
mkdir -p backup
trap 'rm -f backup/kekebeauty.dump' EXIT

restic() { docker compose run --rm -T restic "$@"; }
value() { sed -n "s/^$1=//p" .env | tail -n 1 | tr -d "'\""; }

echo "$(date '+%F %T') Sauvegarde..."
# Not compressed: restic does it, and then sends only what changed since the day before.
docker compose exec -T postgres pg_dump -U keke -d kekebeauty --format=custom --compress=0 --no-owner > backup/kekebeauty.dump
# A dump that cannot be listed is not a backup.
docker compose exec -T postgres pg_restore --list < backup/kekebeauty.dump > /dev/null

restic cat config > /dev/null 2>&1 || restic init
# The back-office's own dumps are copies of the same database: left out.
restic backup --quiet --exclude /files/private-backups /backup/kekebeauty.dump /files
restic forget --quiet --prune --keep-daily 14 --keep-weekly 8 --keep-monthly 6

case "$(value RESTIC_REPOSITORY)" in
  /*) echo "ATTENTION : cette sauvegarde reste sur ce serveur. S'il est perdu, elle l'est aussi (RESTIC_REPOSITORY)." >&2 ;;
esac
ping="$(value BACKUP_PING_URL)"
[ -z "$ping" ] || curl -fsS -m 20 --retry 3 -o /dev/null "$ping" || echo "BACKUP_PING_URL ne répond pas." >&2
echo "$(date '+%F %T') Sauvegarde terminée."
