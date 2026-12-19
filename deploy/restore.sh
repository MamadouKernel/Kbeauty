#!/bin/sh
# Restores a backup made by backup.sh.
#   sudo sh deploy/restore.sh --list          the backups available
#   sudo sh deploy/restore.sh --test          proves that the latest one can be restored; the site is not touched
#   sudo sh deploy/restore.sh latest          restores the latest one, or the one whose identifier is given (asks first)
# New server: put your copy of deploy/.env back (same keys), run install.sh, then restore.
set -eu
cd "$(dirname "$0")"
umask 077

restic() { docker compose run --rm -T restic "$@"; }
sql() { docker compose exec -T postgres psql -U keke -v ON_ERROR_STOP=1 -At -d "$1" -c "$2"; }

# $1 = snapshot, $2 = new database
load() {
  rm -rf backup/restore
  trap 'rm -rf backup/restore' EXIT
  restic restore "$1" --target /backup/restore --include /backup/kekebeauty.dump
  sql postgres "DROP DATABASE IF EXISTS $2" > /dev/null
  sql postgres "CREATE DATABASE $2" > /dev/null
  docker compose exec -T postgres pg_restore -U keke -d "$2" --no-owner --exit-on-error < backup/restore/backup/kekebeauty.dump
}

case "${1:-}" in
  --list)
    restic snapshots
    ;;
  --test)
    restic check
    load latest kekebeauty_test
    users="$(sql kekebeauty_test 'SELECT count(*) FROM identity.users')"
    categories="$(sql kekebeauty_test 'SELECT count(*) FROM catalog.beauty_categories')"
    sql postgres "DROP DATABASE kekebeauty_test" > /dev/null
    [ "$categories" -gt 0 ] || { echo "ÉCHEC : la base restaurée est vide." >&2; exit 1; }
    echo "$(date '+%F %T') Restauration vérifiée : $users comptes, $categories catégories."
    ;;
  ''|-*)
    sed -n '2,7s/^# //p' "$0"
    exit 1
    ;;
  *)
    echo "Le site va revenir à l'état de la sauvegarde « $1 ». Ce qui a été fait depuis n'y sera plus."
    printf 'Tapez RESTAURER pour continuer : '
    read -r answer
    [ "$answer" = "RESTAURER" ] || { echo "Annulé."; exit 1; }
    load "$1" kekebeauty_restored
    # Whatever happens next, the site is started again.
    trap 'rm -rf backup/restore; docker compose up -d --wait' EXIT
    docker compose stop web api
    # Puts back the missing or changed files and deletes none.
    restic restore "$1" --target / --include /files
    previous="kekebeauty_avant_$(date +%Y%m%d_%H%M%S)"
    # One transaction: either both names change or neither does.
    sql postgres "ALTER DATABASE kekebeauty RENAME TO $previous; ALTER DATABASE kekebeauty_restored RENAME TO kekebeauty"
    echo "Restauré. L'ancienne base est gardée sous le nom $previous ; une fois le site vérifié :"
    echo "  docker compose exec postgres dropdb -U keke $previous"
    ;;
esac
