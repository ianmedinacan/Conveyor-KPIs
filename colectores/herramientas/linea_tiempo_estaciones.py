#!/usr/bin/env python3
"""
linea_tiempo_estaciones.py - Linea de tiempo de las estaciones de CARGA y DESCARGA
(activa / inactiva) por dia de produccion (07:00 a 07:00), con los datos de telemetria
de la base "conveyor". Igual que la "Linea de tiempo del dia" de la pestana Paros.
Ademas mide las PAUSAS MAS GRANDES de cada estacion con la maquina operando y las pone
en una tabla.

  Un dia      -> un renglon por estado: Carga activa, Carga inactiva, Descarga activa,
                 Descarga inactiva (lo gris es la linea apagada, lo rojo la falla) y,
                 abajo, la tabla de las pausas mas grandes.
  Varios dias -> un renglon por dia, con la carga arriba y la descarga abajo
                 (oscuro = activa, claro = inactiva, vacio = sin ciclo) y la tabla.

Pausa = el tiempo entre un ciclo ACTIVO de la estacion y el siguiente. Solo cuenta el tiempo
con la maquina OPERANDO: lo que cae con la linea apagada o en falla del conveyor no cuenta, y un
rato sin ningun ciclo de ningun tipo es falta de datos, no pausa. El horno parado si cuenta
(la linea sigue operando), pero la tabla dice cuanto fue, igual que la falla y el apagado.

Requisitos (una sola vez):
    pip install "psycopg[binary]" matplotlib

Uso:
    python linea_tiempo_estaciones.py                         (hoy)
    python linea_tiempo_estaciones.py --dia 2026-10-14
    python linea_tiempo_estaciones.py --desde 2026-10-06 --hasta 2026-10-14
    python linea_tiempo_estaciones.py --dia 2026-10-14 --top 15      (cuantas pausas por estacion)
    python linea_tiempo_estaciones.py --dia 2026-10-14 --mostrar     (ademas abre la ventana)

Guarda junto a este archivo:
    estaciones_AAAA-MM-DD.png   la grafica con la tabla
    pausas_AAAA-MM-DD.csv       la tabla de pausas (se abre en Excel)
Los minutos y el uso (activa / (activa + inactiva)) no cuentan lo que cae con la linea
apagada, igual que la pestana Estaciones.
Solo lee; usa el usuario de solo lectura de la pagina (kpi_reader).
"""

import argparse
import csv
import getpass
import os
import sys
from datetime import datetime, timedelta

try:
    import psycopg
except ImportError:
    sys.exit('Falta psycopg.  Instala con:  pip install "psycopg[binary]"')
try:
    import matplotlib
    import matplotlib.pyplot as plt
    import matplotlib.dates as mdates
    from matplotlib.patches import Patch
except ImportError:
    sys.exit("Falta matplotlib.  Instala con:  pip install matplotlib")

# ============================================================ CONFIGURACION
# >>> EDITA SOLO ESTA SECCION <<<
PG_HOST     = "10.105.72.79"      # IP del servidor PostgreSQL
PG_PORT     = 5432
PG_BASE     = "conveyor"
PG_USUARIO  = "kpi_reader"        # usuario de solo lectura
PG_PASSWORD = ""                  # vacio = la pide al correr (no se muestra al escribirla)
MAQUINA_ID  = 1                   # maquina de telemetria del conveyor
ZONA        = "America/Mexico_City"
TOP_PAUSAS  = 10                  # pausas mas grandes por estacion en la tabla
PAUSA_MIN   = 1.0                 # minutos: pausas mas cortas no se cuentan
# ==========================================================================
# (Tambien se pueden dar con las variables PGHOST, PGPORT, PGDATABASE, PGUSER, PGPASSWORD.)

# Clase de cada tag de telemetria (mismo criterio que la pagina).
CLASES = {
    "TIME_LOAD_ACTIVE_SEC":   "carga_activa",
    "TIME_LOAD_STAND_SEC":    "carga_inactiva",
    "TIME_UNLOAD_ACTIVE_SEC": "descarga_activa",
    "TIME_UNLOAD_STAND_SEC":  "descarga_inactiva",
    "TIME_SHUT_DOWN_SEC":     "apagado",
    "TIME_CVY_FAULT_SEC":     "falla",
    "TIME_STOP_OVEN_SEC":     "horno",
}
ESTACIONES = [("Carga", "carga"), ("Descarga", "descarga")]
# Colores de la pagina (pestana Paros): activa = azul, inactiva = azul claro, apagado = gris, falla = naranja.
COLOR = {"activa": "#2a78d6", "inactiva": "#86b6ef", "apagado": "#b9b8b2", "falla": "#eb6834", "horno": "#4a3aa7"}
TEXTO, TEXTO2, TEXTO3, REJILLA, FONDO, PISTA = "#1f1f1d", "#5f5e5a", "#8a8984", "#e4e3df", "#fcfcfb", "#f1f0ec"

# Las horas salen ya en hora de la planta (sin zona), para no depender de la zona de la compu.
SQL = """
WITH prm AS (
    SELECT (%(desde)s::date + time '07:00') AT TIME ZONE %(zona)s AS desde,
           (%(hasta)s::date + 1 + time '07:00') AT TIME ZONE %(zona)s AS hasta,
           %(maq)s::int AS maq
), tg AS (
    SELECT t.tag_id, t.codigo, upper(btrim(t.nombre_tag_plc)) AS plc
    FROM telemetria.tags t, prm
    WHERE t.maquina_id = prm.maq AND upper(btrim(t.nombre_tag_plc)) = ANY(%(plcs)s)
), ci AS (
    -- ciclos cerrados
    SELECT tg.plc, c.ts_inicio AS ini, c.ts_fin AS fin, false AS abierto
    FROM prm
    CROSS JOIN telemetria.v_ciclos c
    JOIN tg ON tg.tag_id = c.tag_id
    WHERE c.maquina_id = prm.maq AND c.estado <> 'ABIERTO' AND c.ts_fin IS NOT NULL
      AND c.ts_inicio < prm.hasta AND c.ts_fin > prm.desde
      AND c.ts_inicio > prm.desde - interval '8 days'
    UNION ALL
    -- ciclos que siguen abiertos: hasta ahora (si el PLC no lo actualiza hace mas de 10 min, hasta su
    -- ultima actualizacion, igual que la pagina)
    SELECT tg.plc, a.ts_inicio,
           least(prm.hasta, CASE WHEN now() - a.actualizado_en > interval '10 minutes'
                                 THEN greatest(a.actualizado_en, a.ts_inicio) ELSE now() END), true
    FROM prm
    CROSS JOIN telemetria.v_ciclos_abiertos a
    JOIN tg ON tg.codigo = a.codigo
    WHERE a.maquina_id = prm.maq AND a.ts_inicio < prm.hasta AND now() > prm.desde
)
SELECT plc, ini AT TIME ZONE %(zona)s, fin AT TIME ZONE %(zona)s, abierto,
       now() AT TIME ZONE %(zona)s
FROM ci WHERE fin > ini ORDER BY 2
"""

DIAS_ES = ["lun", "mar", "mié", "jue", "vie", "sáb", "dom"]


def nombre_dia(d):
    return f"{DIAS_ES[d.weekday()]} {d:%d/%m}"


def conectar():
    host = os.environ.get("PGHOST", PG_HOST)
    port = int(os.environ.get("PGPORT", PG_PORT))
    base = os.environ.get("PGDATABASE", PG_BASE)
    usuario = os.environ.get("PGUSER", PG_USUARIO)
    clave = os.environ.get("PGPASSWORD", PG_PASSWORD)
    if not clave:
        clave = getpass.getpass(f"Contrasena de {usuario}: ")
    try:
        return psycopg.connect(host=host, port=port, dbname=base, user=usuario, password=clave,
                               connect_timeout=10, application_name="linea_tiempo_estaciones")
    except Exception as e:
        sys.exit(f"No se pudo conectar a {host}:{port}/{base} como {usuario}: {e}")


def dia_produccion_hoy():
    return (datetime.now() - timedelta(hours=7)).date()


AHORA = None   # hora de la base (planta), se llena al leer


def leer(conn, desde, hasta):
    global AHORA
    with conn.cursor() as cur:
        cur.execute(SQL, {"desde": desde, "hasta": hasta, "zona": ZONA, "maq": MAQUINA_ID, "plcs": list(CLASES)})
        filas = cur.fetchall()
        if not filas:
            cur.execute("SELECT now() AT TIME ZONE %s", (ZONA,))
            AHORA = cur.fetchone()[0]
    if filas:
        AHORA = filas[0][4]
    return [(CLASES[plc], ini, fin, ab) for plc, ini, fin, ab, _ in filas]


# ---------------------------------------------------------------- tramos de tiempo
def unir(tramos):
    """Une tramos que se enciman: [(a, b), ...] ordenados y sin enciman."""
    out = []
    for a, b in sorted(tramos):
        if out and a <= out[-1][1]:
            out[-1] = (out[-1][0], max(out[-1][1], b))
        else:
            out.append((a, b))
    return out


def traslape(a, b, tramos):
    """Segundos de [a, b) que caen dentro de 'tramos' (ya unidos)."""
    return sum(max(0.0, (min(b, y) - max(a, x)).total_seconds()) for x, y in tramos if y > a and x < b)


def restar(tramos, quitar):
    """tramos − quitar (los dos ya unidos)."""
    out = []
    for a, b in tramos:
        cortes = [(a, b)]
        for x, y in quitar:
            nuevos = []
            for c, d in cortes:
                if y <= c or x >= d:
                    nuevos.append((c, d))
                    continue
                if x > c:
                    nuevos.append((c, x))
                if y < d:
                    nuevos.append((y, d))
            cortes = nuevos
        out.extend(cortes)
    return out


def recortar(ciclos, ini, fin):
    """Tramos de cada clase dentro de [ini, fin)."""
    out = {}
    for clase, a, b, ab in ciclos:
        a2, b2 = max(a, ini), min(b, fin)
        if b2 > a2:
            out.setdefault(clase, []).append((a2, b2, ab))
    return out


def minutos(tramos, menos=()):
    """Minutos de los tramos, sin contar lo que cae en 'menos' (la linea apagada), como la pagina."""
    m = unir([(a, b) for a, b, *_ in menos])
    return sum((b - a).total_seconds() - traslape(a, b, m) for a, b, *_ in tramos) / 60


def turno(t):
    """1 = 07:00–15:30, 2 = 15:30–01:00, 3 = 01:00–07:00."""
    hm = t.hour * 60 + t.minute
    return 1 if 7 * 60 <= hm < 15 * 60 + 30 else 3 if 60 <= hm < 7 * 60 else 2


def pausas_del_dia(t, ini, fin, dia):
    """
    Pausas de cada estacion en [ini, fin): huecos entre ciclos ACTIVOS. Del hueco solo cuenta el tiempo
    con la maquina operando (sin apagado ni falla del conveyor). El horno parado SI cuenta (la linea
    sigue operando), pero se dice cuanto fue. Un rato sin ningun ciclo de ningun tipo es falta de
    datos y no se cuenta. La falla, el apagado y el horno dentro del hueco se dan aparte.
    """
    fin_real = min(fin, AHORA) if AHORA else fin             # lo que todavia no pasa no cuenta
    apag = unir([(a, b) for a, b, _ in t.get("apagado", [])])
    falla = restar(unir([(a, b) for a, b, _ in t.get("falla", [])]), apag)   # apagado manda sobre falla
    parado = unir(apag + falla)
    horno = restar(unir([(a, b) for a, b, _ in t.get("horno", [])]), parado)
    # con dato = algún ciclo de cualquier tipo; un rato sin ningún ciclo es falta de datos, no pausa
    cubierto = unir([(a, b) for tr in t.values() for a, b, _ in tr])
    out = []
    for nombre, est in ESTACIONES:
        act = unir([(a, b) for a, b, _ in t.get(est + "_activa", [])])
        bordes = [ini] + [x for tr in act for x in tr] + [fin_real]
        for k in range(0, len(bordes) - 1, 2):
            a, b = bordes[k], bordes[k + 1]
            cub = [(max(a, x), min(b, y)) for x, y in cubierto if y > a and x < b]   # con dato
            if b <= a or not cub:
                continue
            a2, b2 = min(x for x, _ in cub), max(y for _, y in cub)
            seg_op = sum((y - x).total_seconds() - traslape(x, y, parado) for x, y in cub)
            if seg_op / 60 < PAUSA_MIN:
                continue
            notas = []
            if a == ini and a2 == ini:
                notas.append("viene de antes de las 07:00")
            if b == fin_real and act and k + 1 == len(bordes) - 1:
                notas.append("sin ciclo activo hasta el final del día" if b2 >= b - timedelta(minutes=1)
                             else f"sin datos después de las {b2:%H:%M}")
            if not act:
                notas.append("sin ciclo activo en todo el día")
            out.append({
                "dia": dia, "estacion": nombre, "desde": a2, "hasta": b2,
                "min_operando": seg_op / 60, "min_total": (b2 - a2).total_seconds() / 60,
                "min_falla": traslape(a2, b2, falla) / 60, "min_apagado": traslape(a2, b2, apag) / 60,
                "min_horno": traslape(a2, b2, horno) / 60,
                "turno": turno(a2), "nota": " · ".join(notas),
            })
    return out


def mejores(pausas, top):
    """Las 'top' pausas mas grandes de cada estacion (por minutos con la maquina operando)."""
    out = []
    for nombre, _ in ESTACIONES:
        p = sorted((x for x in pausas if x["estacion"] == nombre), key=lambda x: -x["min_operando"])[:top]
        for i, x in enumerate(p, 1):
            out.append({**x, "n": i})
    return out


def h(m):
    return f"{int(m // 60)} h {int(round(m % 60)):02d} min" if m >= 60 else f"{m:.0f} min"


def hm(m):
    return f"{int(m // 60)}:{int(round(m % 60)):02d}" if m >= 60 else f"{m:.0f} min"


# ---------------------------------------------------------------- tabla (consola, CSV e imagen)
def imprimir(tabla, varios):
    print()
    for nombre, _ in ESTACIONES:
        filas = [x for x in tabla if x["estacion"] == nombre]
        print(f"  Pausas más grandes de la {nombre.upper()} con la máquina operando:")
        if not filas:
            print("    (ninguna)")
            continue
        print(f"    {'#':>2}  {'Día' if varios else '':<10}{'Desde':>6}  {'Hasta':>6}  {'Operando':>9}  {'Horno':>7}  {'Falla':>7}  {'Apagado':>8}  Turno  Nota")
        for x in filas:
            print(f"    {x['n']:>2}  {nombre_dia(x['dia']) if varios else '':<10}{x['desde']:%H:%M}  {x['hasta']:%H:%M}  "
                  f"{hm(x['min_operando']):>9}  {hm(x['min_horno']) if x['min_horno'] >= 0.5 else '–':>7}  "
                  f"{hm(x['min_falla']) if x['min_falla'] >= 0.5 else '–':>7}  "
                  f"{hm(x['min_apagado']) if x['min_apagado'] >= 0.5 else '–':>8}  {x['turno']:>5}  {x['nota']}")
        print()


def guardar_csv(tabla, archivo):
    with open(archivo, "w", newline="", encoding="utf-8-sig") as f:
        w = csv.writer(f)
        w.writerow(["Estación", "#", "Día de producción", "Desde", "Hasta", "Minutos con la máquina operando",
                    "Minutos totales", "Minutos con el horno parado", "Minutos en falla", "Minutos apagada", "Turno", "Nota"])
        for x in tabla:
            w.writerow([x["estacion"], x["n"], x["dia"].isoformat(), f"{x['desde']:%Y-%m-%d %H:%M}", f"{x['hasta']:%Y-%m-%d %H:%M}",
                        round(x["min_operando"], 1), round(x["min_total"], 1), round(x["min_horno"], 1), round(x["min_falla"], 1),
                        round(x["min_apagado"], 1), x["turno"], x["nota"]])


def dibujar_tablas(fig, area, tabla, varios):
    """Las dos tablas (carga y descarga) lado a lado en el espacio 'area' de la figura."""
    cols = (["#", "Día"] if varios else ["#"]) + ["Desde", "Hasta", "Pausa", "Horno parado", "En falla", "Turno"]
    anchos = ([0.06, 0.15] if varios else [0.07]) + [0.12, 0.12, 0.14, 0.17, 0.14, 0.1]
    for i, (nombre, _) in enumerate(ESTACIONES):
        ax = fig.add_axes([area[0] + i * area[2] / 2 + 0.005, area[1], area[2] / 2 - 0.02, area[3]])
        ax.axis("off")
        filas = [x for x in tabla if x["estacion"] == nombre]
        ax.set_title(f"Pausas más grandes de la {nombre.lower()} · minutos con la máquina operando", loc="left",
                     fontsize=10.5, fontweight="bold", color=TEXTO, pad=4)
        if not filas:
            ax.text(0, 0.9, "Ninguna pausa de 1 min o más con la máquina operando.", color=TEXTO2, fontsize=9.5, va="top")
            continue
        celdas = [([str(x["n"])] + ([nombre_dia(x["dia"])] if varios else []) +
                   [f"{x['desde']:%H:%M}", f"{x['hasta']:%H:%M}", hm(x["min_operando"]),
                    hm(x["min_horno"]) if x["min_horno"] >= 0.5 else "–",
                    hm(x["min_falla"]) if x["min_falla"] >= 0.5 else "–", str(x["turno"])]) for x in filas]
        t = ax.table(cellText=celdas, colLabels=cols, loc="upper left", cellLoc="right", colLoc="right", colWidths=anchos,
                     bbox=[0, max(0.0, 1 - 0.083 * (len(celdas) + 1)), 1, min(1.0, 0.083 * (len(celdas) + 1))])
        t.auto_set_font_size(False); t.set_fontsize(9)
        for (r, c), cel in t.get_celld().items():
            cel.set_edgecolor(REJILLA); cel.set_linewidth(0.6)
            cel.visible_edges = "B"
            cel.set_facecolor(FONDO)
            cel.get_text().set_color(TEXTO2 if r == 0 else TEXTO)
            if r == 0:
                cel.get_text().set_fontweight("bold")
            if c == 0:
                cel.get_text().set_ha("center")
            if r > 0 and cols[c] == "Pausa":
                cel.get_text().set_fontweight("bold")


def marcar(ax, tabla, y_de, centro_x, cuantos=5):
    """Número de las pausas más grandes sobre la gráfica (las primeras 'cuantos' de cada estación)."""
    for x in tabla:
        if x["n"] > cuantos:
            continue
        y = y_de(x)
        if y is None:
            continue
        a, b = centro_x(x["desde"]), centro_x(x["hasta"])
        ax.annotate("", xy=(a, y), xytext=(b, y), arrowprops=dict(arrowstyle="|-|,widthA=0.25,widthB=0.25",
                                                                  color=TEXTO2, lw=0.9), annotation_clip=False)
        m = a + (b - a) / 2
        ax.text(m, y, str(x["n"]), ha="center", va="center", fontsize=8, fontweight="bold", color=TEXTO,
                bbox=dict(boxstyle="circle,pad=0.22", fc="#ffffff", ec=TEXTO2, lw=0.9), zorder=6)


# ---------------------------------------------------------------- gráficas
def ejes_hora(ax, ini, fin):
    ax.set_xlim(ini, fin)
    ax.xaxis.set_major_locator(mdates.HourLocator(byhour=range(7, 31, 2)))
    ax.xaxis.set_major_formatter(mdates.DateFormatter("%H:%M"))
    ax.tick_params(axis="x", colors=TEXTO2, labelsize=9, length=0)
    ax.grid(axis="x", color=REJILLA, linewidth=0.8)
    ax.set_axisbelow(True)
    for s in ax.spines.values():
        s.set_visible(False)


def barras(ax, tramos, y, alto, color, z=2):
    if tramos:
        ax.broken_barh([(mdates.date2num(a), mdates.date2num(b) - mdates.date2num(a)) for a, b, *_ in tramos],
                       (y - alto / 2, alto), facecolors=color, edgecolor="none", zorder=z)


def leyenda(ax, y_anc):
    hs = [Patch(color=COLOR["activa"], label="Activa (cargando / descargando)"),
          Patch(color=COLOR["inactiva"], label="Inactiva (stand by)"),
          Patch(color=COLOR["apagado"], alpha=0.5, label="Línea apagada"),
          Patch(color=COLOR["falla"], alpha=0.35, label="Falla del conveyor"),
          Patch(color=COLOR["horno"], alpha=0.25, label="Horno parado")]
    ax.legend(handles=hs, loc="upper left", bbox_to_anchor=(0, y_anc), ncol=5, frameon=False, fontsize=9, labelcolor=TEXTO2,
              borderaxespad=0, handlelength=1.4)


def fondo_paros(ax, t, y0, y1, transformar=lambda v: v):
    for a, b, _ in t.get("apagado", []):
        ax.fill_between([transformar(a), transformar(b)], y0, y1, color=COLOR["apagado"], alpha=0.35, linewidth=0, zorder=1)
    for a, b, _ in t.get("falla", []):
        ax.fill_between([transformar(a), transformar(b)], y0, y1, color=COLOR["falla"], alpha=0.22, linewidth=0, zorder=1)
    for a, b, _ in t.get("horno", []):
        ax.fill_between([transformar(a), transformar(b)], y0, y1, color=COLOR["horno"], alpha=0.14, linewidth=0, zorder=1)


def un_dia(conn, dia, top, mostrar):
    ini = datetime.combine(dia, datetime.min.time()) + timedelta(hours=7)
    fin = ini + timedelta(days=1)
    t = recortar(leer(conn, dia, dia), ini, fin)
    tabla = mejores(pausas_del_dia(t, ini, fin, dia), top)

    renglones = [("Carga activa", "carga_activa", COLOR["activa"]),
                 ("Carga inactiva", "carga_inactiva", COLOR["inactiva"]),
                 ("Descarga activa", "descarga_activa", COLOR["activa"]),
                 ("Descarga inactiva", "descarga_inactiva", COLOR["inactiva"])]
    n = len(renglones)
    filas_tabla = max([sum(1 for x in tabla if x["estacion"] == e) for e, _ in ESTACIONES] + [1])
    alto_tabla = 0.30 * (filas_tabla + 1) + 0.6
    alto = 4.4 + alto_tabla
    fig = plt.figure(figsize=(14, alto), dpi=120)
    fig.patch.set_facecolor(FONDO)
    frac_t = alto_tabla / alto
    ax = fig.add_axes([0.105, frac_t + 0.75 / alto, 0.88, (4.4 - 1.55) / alto])
    ax.set_facecolor(FONDO)
    fondo_paros(ax, t, -0.6, n - 0.4)
    for i, (nombre, clase, color) in enumerate(renglones):
        y = n - 1 - i
        ax.axhspan(y - 0.33, y + 0.33, color=PISTA, linewidth=0, zorder=0)
        barras(ax, t.get(clase, []), y, 0.66, color)
    if AHORA and ini < AHORA < fin:   # lo que todavia no pasa
        ax.axvspan(AHORA, fin, color="#ffffff", alpha=0.75, linewidth=0, hatch="////", edgecolor=REJILLA, zorder=3)
    ax.set_yticks(range(n))
    ax.set_yticklabels([r[0] for r in reversed(renglones)], color=TEXTO, fontsize=10)
    ax.tick_params(axis="y", length=0)
    ax.set_ylim(-0.6, n - 0.4)
    ejes_hora(ax, ini, fin)
    # números de las 5 pausas más grandes de cada estación, sobre su renglón de "activa"
    marcar(ax, tabla, lambda x: n - 1 if x["estacion"] == "Carga" else n - 3, lambda v: v)

    def uso(est):
        ap = t.get("apagado", [])
        ma, mi = minutos(t.get(est + "_activa", []), ap), minutos(t.get(est + "_inactiva", []), ap)
        return ma, mi, (100 * ma / (ma + mi) if ma + mi else None)
    ca, ci, cu = uso("carga")
    da, di, du = uso("descarga")
    pct = lambda v: "–" if v is None else f"{v:.1f} %"
    fig.text(0.012, 1 - 0.3 / alto, f"Estaciones de carga y descarga · día de producción {nombre_dia(dia)}/{dia:%Y} (07:00 a 07:00)",
             fontsize=13, fontweight="bold", color=TEXTO, va="top")
    fig.text(0.012, 1 - 0.62 / alto, f"Carga: activa {h(ca)} · inactiva {h(ci)} · uso {pct(cu)}      "
             f"Descarga: activa {h(da)} · inactiva {h(di)} · uso {pct(du)}      los números = pausas más grandes (tabla de abajo)",
             fontsize=10, color=TEXTO2, va="top")
    leyenda(ax, -0.5 / (4.4 - 1.55) * 1.0)
    dibujar_tablas(fig, [0.012, 0.02, 0.976, frac_t - 0.04], tabla, False)

    carpeta = os.path.dirname(os.path.abspath(__file__))
    archivo = os.path.join(carpeta, f"estaciones_{dia:%Y-%m-%d}.png")
    fig.savefig(archivo, facecolor=FONDO)
    guardar_csv(tabla, os.path.join(carpeta, f"pausas_{dia:%Y-%m-%d}.csv"))
    print(f"Listo: {archivo}")
    print(f"       {os.path.join(carpeta, f'pausas_{dia:%Y-%m-%d}.csv')}")
    print(f"  Carga:    activa {h(ca)}, inactiva {h(ci)}, uso {pct(cu)}")
    print(f"  Descarga: activa {h(da)}, inactiva {h(di)}, uso {pct(du)}")
    imprimir(tabla, False)
    if mostrar:
        plt.show()


def varios_dias(conn, desde, hasta, top, mostrar):
    dias = [desde + timedelta(days=i) for i in range((hasta - desde).days + 1)]
    ciclos = leer(conn, desde, hasta)
    base = datetime(2000, 1, 1, 7)          # todos los días sobre el mismo eje de 07:00 a 07:00
    por_dia, todas = {}, []
    for dia in dias:
        ini = datetime.combine(dia, datetime.min.time()) + timedelta(hours=7)
        t = recortar(ciclos, ini, ini + timedelta(days=1))
        por_dia[dia] = (ini, t)
        todas += pausas_del_dia(t, ini, ini + timedelta(days=1), dia)
    tabla = mejores(todas, top)

    filas_tabla = max([sum(1 for x in tabla if x["estacion"] == e) for e, _ in ESTACIONES] + [1])
    alto_tabla = 0.30 * (filas_tabla + 1) + 0.6
    alto_graf = max(3.2, 0.62 * len(dias) + 1.6)
    alto = alto_graf + alto_tabla
    fig = plt.figure(figsize=(14, alto), dpi=120)
    fig.patch.set_facecolor(FONDO)
    frac_t = alto_tabla / alto
    ax = fig.add_axes([0.075, frac_t + 0.75 / alto, 0.845, (alto_graf - 1.55) / alto])
    ax.set_facecolor(FONDO)
    etiquetas, resumen, fila_de = [], [], {}
    for k, dia in enumerate(dias):
        ini, t = por_dia[dia]
        mover = lambda v, ini=ini: base + (v - ini)
        y = len(dias) - 1 - k
        fila_de[dia] = y
        fondo_paros(ax, t, y - 0.42, y + 0.42, mover)
        ax.axhspan(y + 0.03, y + 0.37, color=PISTA, linewidth=0, zorder=0)
        ax.axhspan(y - 0.37, y - 0.03, color=PISTA, linewidth=0, zorder=0)
        for est, dy in (("carga", 0.2), ("descarga", -0.2)):
            barras(ax, [(mover(a), mover(b)) for a, b, _ in t.get(est + "_activa", [])], y + dy, 0.34, COLOR["activa"])
            barras(ax, [(mover(a), mover(b)) for a, b, _ in t.get(est + "_inactiva", [])], y + dy, 0.34, COLOR["inactiva"])
        if AHORA and ini < AHORA < ini + timedelta(days=1):
            ax.fill_between([mover(AHORA), base + timedelta(days=1)], y - 0.42, y + 0.42,
                            color="#ffffff", alpha=0.75, linewidth=0, hatch="////", edgecolor=REJILLA, zorder=3)
        ap = t.get("apagado", [])
        ca, ci = minutos(t.get("carga_activa", []), ap), minutos(t.get("carga_inactiva", []), ap)
        da, di = minutos(t.get("descarga_activa", []), ap), minutos(t.get("descarga_inactiva", []), ap)
        cu = f"{100 * ca / (ca + ci):.0f} %" if ca + ci else "–"
        du = f"{100 * da / (da + di):.0f} %" if da + di else "–"
        etiquetas.append(nombre_dia(dia))
        resumen.append(f"C {cu} · D {du}")
    ax.set_yticks(range(len(dias)))
    ax.set_yticklabels(list(reversed(etiquetas)), color=TEXTO, fontsize=9.5)
    ax.tick_params(axis="y", length=0)
    ax.set_ylim(-0.6, len(dias) - 0.4)
    ejes_hora(ax, base, base + timedelta(days=1))
    # números de las 5 más grandes de cada estación, en su día
    for x in tabla:
        if x["n"] <= 5:
            ini = por_dia[x["dia"]][0]
            y = fila_de[x["dia"]] + (0.2 if x["estacion"] == "Carga" else -0.2)
            a, b = base + (x["desde"] - ini), base + (x["hasta"] - ini)
            ax.text(a + (b - a) / 2, y, f"{x['estacion'][0]}{x['n']}", ha="center", va="center", fontsize=7.5,
                    fontweight="bold", color=TEXTO, bbox=dict(boxstyle="round,pad=0.18", fc="#ffffff", ec=TEXTO2, lw=0.8), zorder=6)
    der = ax.twinx(); der.set_ylim(ax.get_ylim()); der.set_yticks(range(len(dias)))
    der.set_yticklabels(list(reversed(resumen)), color=TEXTO2, fontsize=9)
    der.tick_params(axis="y", length=0)
    for s in der.spines.values():
        s.set_visible(False)
    fig.text(0.012, 1 - 0.3 / alto, f"Estaciones de carga y descarga · {desde:%d/%m} a {hasta:%d/%m/%Y} · días de producción 07:00 a 07:00",
             fontsize=13, fontweight="bold", color=TEXTO, va="top")
    fig.text(0.012, 1 - 0.62 / alto, "En cada día: arriba la CARGA, abajo la DESCARGA · a la derecha, el uso (activa ÷ (activa + inactiva))"
             " · C1, D1… = pausas más grandes (tabla)", fontsize=10, color=TEXTO2, va="top")
    leyenda(ax, -0.5 / (alto_graf - 1.55))
    dibujar_tablas(fig, [0.012, 0.02, 0.976, frac_t - 0.04], tabla, True)

    carpeta = os.path.dirname(os.path.abspath(__file__))
    nombre = f"{desde:%Y-%m-%d}_a_{hasta:%Y-%m-%d}"
    archivo = os.path.join(carpeta, f"estaciones_{nombre}.png")
    fig.savefig(archivo, facecolor=FONDO)
    guardar_csv(tabla, os.path.join(carpeta, f"pausas_{nombre}.csv"))
    print(f"Listo: {archivo}")
    print(f"       {os.path.join(carpeta, f'pausas_{nombre}.csv')}")
    imprimir(tabla, True)
    if mostrar:
        plt.show()


def main():
    p = argparse.ArgumentParser(description="Línea de tiempo de carga y descarga (activa / inactiva) por día, "
                                            "con las pausas más grandes con la máquina operando.")
    p.add_argument("--dia", help="día de producción AAAA-MM-DD (por defecto hoy)")
    p.add_argument("--desde", help="primer día AAAA-MM-DD (para varios días)")
    p.add_argument("--hasta", help="último día AAAA-MM-DD (para varios días)")
    p.add_argument("--top", type=int, default=TOP_PAUSAS, help=f"pausas por estación en la tabla (por defecto {TOP_PAUSAS})")
    p.add_argument("--mostrar", action="store_true", help="además de guardar la imagen, abrir la ventana")
    a = p.parse_args()
    if not a.mostrar:
        matplotlib.use("Agg")
    top = max(1, min(50, a.top))
    fecha = lambda s: datetime.strptime(s, "%Y-%m-%d").date()
    try:
        conn = conectar()
        if a.desde or a.hasta:
            desde = fecha(a.desde) if a.desde else dia_produccion_hoy() - timedelta(days=6)
            hasta = fecha(a.hasta) if a.hasta else dia_produccion_hoy()
            if hasta < desde:
                sys.exit("--hasta es antes que --desde.")
            if (hasta - desde).days > 61:
                sys.exit("Máximo 62 días por gráfica.")
            varios_dias(conn, desde, hasta, top, a.mostrar)
        else:
            un_dia(conn, fecha(a.dia) if a.dia else dia_produccion_hoy(), top, a.mostrar)
    except ValueError:
        sys.exit("Las fechas van como AAAA-MM-DD, por ejemplo 2026-10-14.")
    except psycopg.errors.InsufficientPrivilege as e:
        sys.exit(f"El usuario no tiene permiso de leer la telemetría (script 14 / 04): {e}")


if __name__ == "__main__":
    main()
