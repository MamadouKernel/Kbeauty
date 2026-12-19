#!/bin/sh
# Installs Keke Beauty on this server, or updates it. Safe to run again.
#   sudo sh deploy/install.sh                    (update: git pull, then the same command)
# First run: creates deploy/.env, draws the secrets and lists what is left to fill in.
set -eu
cd "$(dirname "$0")"
umask 077

[ "$(id -u)" -eq 0 ] || { echo "Lancez ce script avec sudo." >&2; exit 1; }
docker compose version >/dev/null 2>&1 || { echo "Docker n'est pas installé : https://docs.docker.com/engine/install/" >&2; exit 1; }
command -v openssl >/dev/null || { echo "Installez openssl (apt install openssl)." >&2; exit 1; }

[ -f .env ] || cp .env.example .env
chmod 600 .env

value() { sed -n "s/^$1=//p" .env | tail -n 1 | tr -d "'\""; }

draw() { # $1 = variable, $2 = random value, used only when the variable is still empty
  [ -n "$(value "$1")" ] || { sed -i "/^$1=/d" .env; printf '%s=%s\n' "$1" "$2" >> .env; }
}
# No = + / in these: they also go into a connection string.
draw POSTGRES_PASSWORD "$(openssl rand -hex 24)"
draw JWT_SIGNING_KEY "$(openssl rand -hex 48)"
draw RESTIC_PASSWORD "$(openssl rand -hex 24)"
# Must be exactly 32 bytes in base64.
draw DATA_PROTECTION_KEK "$(openssl rand -base64 32)"

required="DOMAIN CONTACT_EMAIL SMTP_HOST SMTP_FROM RESTIC_REPOSITORY"
[ "$(value PAYMENTS_PROVIDER)" != "Winipay" ] || required="$required WINIPAY_APPLY_KEY WINIPAY_TOKEN"
missing=""
for name in $required; do
  [ -n "$(value "$name")" ] || missing="$missing $name"
done
if [ -n "$missing" ]; then
  echo "À remplir dans $(pwd)/.env, puis relancez ce script :"
  for name in $missing; do echo "  - $name"; done
  exit 1
fi
domain="$(value DOMAIN)"

# An update may change the database: back it up first.
if [ -n "$(docker compose ps -q --status running postgres)" ]; then
  sh ./backup.sh
fi

docker compose build --pull
docker compose up -d --wait --wait-timeout 300 --remove-orphans
docker image prune -f >/dev/null

# Every night, a backup; every Sunday, the proof that it can be restored.
cat > /etc/cron.d/keke-beauty <<CRON
PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
15 2 * * * root sh '$(pwd)/backup.sh' >> /var/log/keke-beauty-backup.log 2>&1
45 3 * * 0 root sh '$(pwd)/restore.sh' --test >> /var/log/keke-beauty-backup.log 2>&1
CRON
chmod 644 /etc/cron.d/keke-beauty

echo "Les services tournent. Vérification de https://$domain ..."
if curl -fsS --retry 12 --retry-delay 5 --retry-all-errors -o /dev/null "https://$domain/health/ready" 2>/dev/null; then
  echo "PRÊT : https://$domain"
else
  echo "Le site ne répond pas encore en HTTPS. Vérifiez que le DNS de $domain pointe vers ce serveur et que les ports 80 et 443 sont" >&2
  echo "ouverts, puis : cd $(pwd) && docker compose logs caddy" >&2
fi
echo "Première installation : lancez « sudo sh deploy/backup.sh » et copiez deploy/.env dans votre coffre de mots de passe."
