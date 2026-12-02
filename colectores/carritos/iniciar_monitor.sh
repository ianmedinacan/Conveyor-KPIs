#!/usr/bin/env bash
# iniciar_monitor.sh - Corre el monitor A MANO en Linux, con la configuracion
# de carritos.conf (para la primera prueba). En operacion normal lo arranca
# systemd con carritos-monitor.service. Ctrl+C para detener.
set -euo pipefail
CARPETA="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [[ ! -f "$CARPETA/carritos.conf" ]]; then
    echo "No encuentro $CARPETA/carritos.conf" >&2; exit 1
fi
set -a; source "$CARPETA/carritos.conf"; set +a

exec "$CARPETA/venv/bin/python" -u "$CARPETA/Carritos_Monitor_pg.py"
