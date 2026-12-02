#!/usr/bin/env bash
# respaldo_conveyor.sh - Respaldo diario de la base "conveyor" (LINUX).
# Se programa con cron (Anexo del manual). Guarda un .dump por dia y borra
# los de mas de DIAS dias.

# ---- AJUSTA ESTOS VALORES ---------------------------------------------------
DESTINO=/var/backups/conveyor           # carpeta de respaldos
DIAS=30                                      # dias que se conservan
export PGPASSFILE=/opt/carritos/sql/pgpass_admin.conf
PGHOST_RESPALDO=localhost
PGPORT_RESPALDO=5432
# -----------------------------------------------------------------------------

set -uo pipefail
mkdir -p "$DESTINO"
ARCHIVO="$DESTINO/conveyor_$(date +%F).dump"

if pg_dump -h "$PGHOST_RESPALDO" -p "$PGPORT_RESPALDO" -U carritos_admin -d conveyor -Fc -f "$ARCHIVO"; then
    echo "$(date -Is)  OK  $ARCHIVO  $(du -k "$ARCHIVO" | cut -f1) KB" >> "$DESTINO/respaldos.log"
else
    echo "$(date -Is)  ERROR: pg_dump fallo" >> "$DESTINO/respaldos.log"
    exit 1
fi

find "$DESTINO" -name 'conveyor_*.dump' -mtime +"$DIAS" -delete
