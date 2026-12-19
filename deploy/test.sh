#!/bin/bash
# Installs the production stack on a throw-away machine (CI only: it fills deploy/.env with test values), then checks HTTPS, backup and restore.
set -euo pipefail
cd "$(dirname "$0")"
[ "${1:-}" = "--force" ] || { echo "CI only: it replaces the settings and the data of this machine (--force)." >&2; exit 1; }
[ ! -f .env ] || { echo "deploy/.env exists: this is not a throw-away machine." >&2; exit 1; }
step() { echo; echo "=== $1"; }
psql() { docker compose exec -T postgres psql -U keke -d kekebeauty -At -v ON_ERROR_STOP=1 -c "$1"; }
api_sh() { docker compose exec -T api sh -c "$1"; }
trap '[ $? -eq 0 ] || docker compose logs --tail 60 || true' EXIT

step "Without settings, the installer lists them and stops"
if sh install.sh > first-run.txt; then echo "should have stopped" >&2; exit 1; fi
grep -q -- '- DOMAIN' first-run.txt
rm first-run.txt
set_value() { sed -i "s|^$1=.*|$1=$2|" .env; }
set_value DOMAIN localhost
set_value CONTACT_EMAIL contact@example.com
set_value SMTP_HOST smtp.example.com
set_value SMTP_FROM noreply@example.com
set_value WINIPAY_APPLY_KEY ci
set_value WINIPAY_TOKEN ci
set_value RESTIC_REPOSITORY /backup/repository
secrets="$(grep -E '^(POSTGRES_PASSWORD|JWT_SIGNING_KEY|DATA_PROTECTION_KEK|RESTIC_PASSWORD)=.' .env)"
[ "$(wc -l <<< "$secrets")" -eq 4 ]

step "Installation (Caddy signs its own certificate for localhost)"
sh install.sh

step "HTTPS, redirection, headers"
curl -fsSk --retry 10 --retry-delay 2 --retry-all-errors https://localhost/health/ready
grep -q salon-de-coiffure <<< "$(curl -fsSk https://localhost/api/v1/categories)"
grep -qi '<html' <<< "$(curl -fsSk https://localhost/)"
[ "$(curl -s -o /dev/null -w '%{redirect_url}' http://localhost/)" = "https://localhost/" ]
grep -qi '^strict-transport-security' <<< "$(curl -skI https://localhost/)"
published="$(docker compose ps --format '{{.Service}} {{.Ports}}' | grep -E '0\.0\.0\.0|\[::\]' | cut -d' ' -f1 | sort -u)"
[ "$published" = "caddy" ] || { echo "published ports: $published" >&2; exit 1; }

step "Backup"
# As the API's own user: also proves that it can write in the volume.
api_sh 'mkdir -p /files/public-media /files/private-backups && echo photo > /files/public-media/ci.webp && echo x > /files/private-backups/ci.dump'
psql "CREATE TABLE public.ci_check AS SELECT 1 AS version" > /dev/null
sh backup.sh
[ ! -f backup/kekebeauty.dump ]
docker compose run --rm -T restic ls latest > content.txt
grep -q '^/files/public-media/ci.webp' content.txt
if grep -q 'ci.dump' content.txt; then echo "private-backups should be left out" >&2; exit 1; fi
rm content.txt
sh restore.sh --test

step "Restore"
psql "UPDATE public.ci_check SET version = 2" > /dev/null
api_sh 'rm /files/public-media/ci.webp'
if echo non | sh restore.sh latest; then echo "should have been cancelled" >&2; exit 1; fi
[ "$(psql 'SELECT version FROM public.ci_check')" = "2" ]
echo RESTAURER | sh restore.sh latest
[ "$(psql 'SELECT version FROM public.ci_check')" = "1" ]
[ "$(api_sh 'cat /files/public-media/ci.webp')" = "photo" ]
[ "$(docker compose exec -T postgres psql -U keke -d postgres -At -c "SELECT count(*) FROM pg_database WHERE datname LIKE 'kekebeauty_avant_%'")" = "1" ]
curl -fsSk --retry 10 --retry-delay 2 --retry-all-errors https://localhost/health/ready

step "Second installation: backs up first, keeps the secrets"
sh install.sh | tee second-run.txt
grep -q 'Sauvegarde terminée' second-run.txt
rm second-run.txt
[ "$(grep -E '^(POSTGRES_PASSWORD|JWT_SIGNING_KEY|DATA_PROTECTION_KEK|RESTIC_PASSWORD)=.' .env)" = "$secrets" ]
echo; echo "OK"
