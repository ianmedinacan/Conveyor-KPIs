#!/usr/bin/env python3
"""
Carritos_Monitor_pg.py — Actualiza carriers_conveyor (PostgreSQL) SOLO cuando cambia
algo en un carrito (por evento), en vez de reescribir las 200 filas en
cada barrido.
 
Corre en un loop continuo (Ctrl+C para detener). Es independiente de
monitor_telemetria.py: no toca tags de telemetria, solo se dedica al
catalogo de carritos.
 
Como decide que cambio:
  * Cada barrido lee CARRIER_DB[0..199] completo (con el PLC no hay otra
    forma de saber si algo cambio sin leerlo). Por defecto lo lee en UNA
    sola llamada (CARRITOS_MODO_LECTURA = arreglo); si el PLC no la acepta, cambia
    solo al modo por tags y lo avisa en consola.
  * Se calcula la Huella (MD5 de los campos) de cada carrito y se
    compara contra la del barrido anterior, guardada en memoria.
  * SOLO se manda UPDATE de los carritos cuya Huella cambio (o que se
    ven por primera vez). Los que siguen igual NO generan UPDATE.
 
Regla de la tabla (igual que siempre):
  * carriers_conveyor ya debe existir con sus 200 filas fijas
    (se crean con 01_Carriers_Conveyor_pg.sql).
  * Este script SOLO hace UPDATE; nunca inserta ni borra filas.
  * Los eventos de carga/descarga (tabla cargas_carrier) los genera un
    trigger en PostgreSQL cuando cambia reader_data; este script no
    necesita saber nada de ellos.
 
Requisitos:
    pip install "psycopg[binary]" pycomm3
 
Configuracion: se edita la seccion CONFIGURACION de este mismo archivo
(servidor, base, usuario, contrasena, MaquinaID). Es lo unico que se cambia.

Uso:
    iniciar_monitor.bat  /  iniciar_monitor.sh     (recomendado)
    python Carritos_Monitor_pg.py                  (Ctrl+C para detener)
"""
 
import hashlib
import os
import socket
import sys
import time
from datetime import datetime
 
try:
    import psycopg
    from psycopg.rows import dict_row
except ImportError:
    sys.exit('Falta psycopg.  Instala con:  pip install "psycopg[binary]"')
 
try:
    from pycomm3 import LogixDriver
except ImportError:
    sys.exit("Falta pycomm3.  Instala con:  pip install pycomm3")
 
import logging
logging.getLogger("pycomm3").setLevel(logging.CRITICAL)
 
 
# ============================================================ CONFIGURACION
# >>> EDITA SOLO ESTA SECCION <<<
# Los textos van entre comillas dobles "..."; los numeros van sin comillas.

PG_HOST     = "10.105.72.79"                 # IP del servidor PostgreSQL
PG_PORT     = 5432                           # puerto de PostgreSQL
PG_BASE     = "conveyor"                     # nombre de la base (en minusculas)
PG_USUARIO  = "carritos_monitor"             # usuario del monitor
PG_PASSWORD = "ESCRIBE_AQUI_LA_CONTRASENA"   # contrasena de carritos_monitor

CONVEYOR_MAQUINA_ID = 4                      # MaquinaID del conveyor en la tabla maquinas

# Modo de lectura del PLC: "arreglo" (una sola llamada) o "tags" (por lotes).
MODO_LECTURA = "arreglo"

# Segundos entre lecturas del PLC.
CARRITOS_POLL_S = 2

# En que fila de la base se guarda cada carrito:
#   "posicion" -> la posicion en el arreglo CARRIER_DB[0..199] (como siempre).
#   "numero"   -> el Carrier_Number que manda el PLC. Usalo solo si el monitor avisa
#                 "Carrier_Number distinto de su posicion" y los numeros son los reales.
CLAVE_CARRITO = "posicion"

# Cierre automatico de eventos atorados: cada hora, los eventos ABIERTOS hace mas de
# estas horas se cierran como INCOMPLETO (necesita el script 12). 0 = no cerrar.
HORAS_CIERRE_AUTOMATICO = 30
# True = solo cierra los que no tienen job; False = cierra todos los atorados.
CIERRE_SOLO_SIN_JOB = False
# ============================================================================

# Nombres internos (no cambiar)
HOST, PORT, DATABASE, USER, PASSWORD = PG_HOST, PG_PORT, PG_BASE, PG_USUARIO, PG_PASSWORD
MODO_LECTURA = str(MODO_LECTURA).strip().lower()
if MODO_LECTURA not in ("arreglo", "tags"):
    sys.exit(f"MODO_LECTURA = '{MODO_LECTURA}': debe ser \"arreglo\" o \"tags\".")
CLAVE_CARRITO = str(CLAVE_CARRITO).strip().lower()
if CLAVE_CARRITO not in ("posicion", "numero"):
    sys.exit(f"CLAVE_CARRITO = '{CLAVE_CARRITO}': debe ser \"posicion\" o \"numero\".")

CARRITOS_CV     = "Program:ccs_ConveyorProgram."
CARRITOS_TOTAL  = 200          # tamano fijo del arreglo CARRIER_DB
CARRITOS_LOTE   = 40           # tags por llamada a plc.read() (solo modo "tags")
CARRITOS_CAMPOS = ["Location", "Reader_Data"]
PP_EXTRA        = 4            # modo "tags": si PartParameters[0] no trae job, revisa [1]..[4]
RESYNC_S        = 900          # cada 15 min vuelve a comparar los 200 carritos contra la base
VERIFICAR_S     = (2, 10, 30)  # segundos despues de un cambio de reader en que se verifica el carrito
CIERRE_S        = 3600         # cada cuanto se revisan los eventos atorados (HORAS_CIERRE_AUTOMATICO)

# Avisos del ultimo barrido (los imprime el heartbeat).
AVISOS = {"distintos": [], "otro_elemento": [], "descartados": [], "fallidas": 0}

# Ultimo valor BUENO leido del PLC por posicion (y su Carrier_Number). En modo
# "tags", si una lectura falla, se usa esto en lugar de escribir NULL.
PREVIOS = {}
PREVIOS_NUM = {}
INACTIVO = ["INACTIVO"] + [None] * 10

# Como funcionan los modos de lectura:
#   "arreglo" -> una sola llamada: CARRIER_DB[0]{200} completo. pycomm3 lo
#                parte en paquetes solo si no cabe en uno. Si el PLC rechaza
#                la lectura, el script cambia solo a "tags" (y vuelve a
#                intentar "arreglo" despues de cada reconexion).
#   "tags"    -> primero Carrier_Number de los 200 y luego los campos de los
#                activos, en lotes de CARRITOS_LOTE tags.


# --------------------------------------------------------------- PostgreSQL

def conectar_sql():
    if not PASSWORD or PASSWORD == "ESCRIBE_AQUI_LA_CONTRASENA":
        sys.exit("Falta la contrasena: escribela en PG_PASSWORD, seccion CONFIGURACION "
                 "de Carritos_Monitor_pg.py.")
    return psycopg.connect(
        host=HOST, port=PORT, user=USER, dbname=DATABASE, password=PASSWORD,
        connect_timeout=10, row_factory=dict_row,
        application_name="Carritos_Monitor",
        options="-c statement_timeout=30000",
    )


def elegir_conveyor(conn):
    cur = conn.cursor()
    cur.execute("SELECT maquina_id AS \"MaquinaID\", nombre AS \"Nombre\", "
                "ip AS \"Ip\", slot AS \"Slot\" FROM maquinas ORDER BY maquina_id")
    maquinas = cur.fetchall()
    conn.commit()

    if CONVEYOR_MAQUINA_ID is not None:
        m = next((m for m in maquinas if m["MaquinaID"] == CONVEYOR_MAQUINA_ID), None)
        if m is None:
            sys.exit(f"CONVEYOR_MAQUINA_ID = {CONVEYOR_MAQUINA_ID} no existe en la tabla maquinas.")
        return m

    print(f"\n{'ID':>4}  {'NOMBRE':<28} IP")
    print("-" * 50)
    for m in maquinas:
        print(f"{m['MaquinaID']:>4}  {str(m['Nombre']):<28} {m['Ip']}")

    ids = {m["MaquinaID"] for m in maquinas}
    while True:
        eleccion = input("\nMaquinaID del conveyor: ").strip()
        try:
            mid = int(eleccion)
        except ValueError:
            print("  Debe ser un numero.")
            continue
        if mid not in ids:
            print("  No existe esa maquina.")
            continue
        return next(m for m in maquinas if m["MaquinaID"] == mid)


# La hora la manda el script (hora del barrido del PLC), no la base: asi
# ultimo_cambio y los ts_carga / ts_descarga que genera el trigger reflejan
# cuando se leyo el PLC.
# "huella IS DISTINCT FROM" evita escribir filas que ya estan iguales en la
# base (p. ej. el primer barrido tras reiniciar el script): no genera
# versiones muertas de filas ni dispara el trigger.
SQL_CARRITOS = """
UPDATE carriers_conveyor SET
    estado         = %s,
    location       = %s,
    reader_data    = %s,
    dwell0         = %s,
    dwell_todos    = %s,
    job            = %s,
    item           = %s,
    dwg            = %s,
    rev            = %s,
    qty_s          = %s,
    qty            = %s,
    huella         = %s,
    ultimo_cambio  = %s,
    ultima_lectura = %s
WHERE carrier_number = %s
  AND huella IS DISTINCT FROM %s
"""


# Igual que SQL_CARRITOS, pero compara los DATOS (no la huella): corrige filas que
# quedaron distintas al PLC aunque su huella coincida.
SQL_RESYNC = """
UPDATE carriers_conveyor SET
    estado = %s, location = %s, reader_data = %s, dwell0 = %s, dwell_todos = %s,
    job = %s, item = %s, dwg = %s, rev = %s, qty_s = %s, qty = %s,
    huella = %s, ultimo_cambio = %s, ultima_lectura = %s
WHERE carrier_number = %s
  AND (estado, location, reader_data, dwell0, dwell_todos, job, item, dwg, rev, qty_s, qty)
      IS DISTINCT FROM
      (%s::varchar, %s::int, %s::int, %s::float8, %s::varchar, %s::varchar,
       %s::varchar, %s::varchar, %s::varchar, %s::int, %s::int)
"""


def resincronizar(conn, barrido, ts):
    """Compara los 200 carritos contra la base y corrige los distintos. Devuelve cuantos."""
    filas = [tuple(vals) + (h, ts, ts, i) + tuple(vals) for i, (vals, h) in barrido.items()]
    with conn.transaction():
        with conn.cursor() as cur:
            cur.executemany(SQL_RESYNC, filas)
            n = cur.rowcount
    return n if n is not None and n > 0 else 0


def verificar_carritos(conn, barrido, indices, ts, estado_sync):
    """
    Verificacion despues de un cambio de reader. Para cada carrito de 'indices':
      1. Catalogo: si job, item, dwg, rev, qty_s, qty (o cualquier dato) en la base
         no coincide con el PLC, lo corrige (SQL_RESYNC compara dato por dato).
      2. Evento: llama fn_sync_evento_carrier (script 09) para que el evento ABIERTO
         tenga los mismos job, item, dwg, rev, qty_s y qty que el catalogo.
    Devuelve (carritos corregidos en catalogo, [(carrito, id_evento, antes, despues)]).
    """
    filas = [tuple(barrido[i][0]) + (barrido[i][1], ts, ts, i) + tuple(barrido[i][0])
             for i in indices]
    eventos = []
    with conn.transaction():
        with conn.cursor() as cur:
            cur.executemany(SQL_RESYNC, filas)
            n = cur.rowcount if cur.rowcount and cur.rowcount > 0 else 0
    if estado_sync.get("funcion", True):
        try:
            with conn.transaction():
                with conn.cursor() as cur:
                    for i in indices:
                        if barrido[i][0][0] != "ACTIVO":
                            continue
                        cur.execute("SELECT ev_id, antes, despues FROM fn_sync_evento_carrier(%s::smallint)", (i,))
                        for r in cur.fetchall():
                            eventos.append((i, r["ev_id"], r["antes"], r["despues"]))
        except psycopg.errors.UndefinedFunction:
            estado_sync["funcion"] = False
            print("    AVISO: falta la funcion fn_sync_evento_carrier (script 09). "
                  "Solo se verifica el catalogo hasta que se corra el script y se reinicie el monitor.")
    return n, eventos


def cerrar_eventos_viejos(conn, estado_cierre):
    """
    Cierra como INCOMPLETO los eventos ABIERTOS hace mas de HORAS_CIERRE_AUTOMATICO
    (funcion fn_cerrar_eventos_viejos del script 12). Devuelve [(evento, carrito, horas)].
    """
    if HORAS_CIERRE_AUTOMATICO <= 0 or not estado_cierre.get("funcion", True):
        return []
    try:
        with conn.transaction():
            with conn.cursor() as cur:
                cur.execute("SELECT ev_id, carrito, horas_abierto FROM fn_cerrar_eventos_viejos(%s, %s)",
                            (int(HORAS_CIERRE_AUTOMATICO), bool(CIERRE_SOLO_SIN_JOB)))
                return [(r["ev_id"], r["carrito"], r["horas_abierto"]) for r in cur.fetchall()]
    except psycopg.errors.UndefinedFunction:
        estado_cierre["funcion"] = False
        print("    AVISO: falta la funcion fn_cerrar_eventos_viejos (script 12). "
              "No se cierran eventos atorados hasta que se corra el script y se reinicie el monitor.")
        return []


def actualizar_cambios(conn, cambios):
    """
    UPDATE solo de los carritos en 'cambios', todo en una transaccion.
    psycopg 3 manda el executemany en modo pipeline: un solo viaje de red
    para todo el lote. Nunca inserta ni borra.
    """
    if not cambios:
        return 0
    with conn.transaction():
        with conn.cursor() as cur:
            cur.executemany(SQL_CARRITOS, cambios)
            escritas = cur.rowcount
    # rowcount = filas que de verdad se escribieron (las que ya estaban iguales
    # en la base no cuentan). Si el driver no lo sabe, se cuenta lo enviado.
    return escritas if escritas is not None and escritas >= 0 else len(cambios)


# --------------------------------------------------------------- utilidades
# (mismas funciones que monitor_telemetria.py)
 
def a_int(valor):
    """
    Convierte a entero. Acepta enteros (12), textos ("12", " 12 ") y numeros con
    decimales del PLC (REAL: 12.0 -> 12, 11.6 -> 12). Si no es un numero, None.
    """
    if valor is None or isinstance(valor, bool):
        return None
    try:
        return int(str(valor).strip())
    except (TypeError, ValueError):
        pass
    try:
        f = float(str(valor).strip())
    except (TypeError, ValueError):
        return None
    if f != f or f in (float("inf"), float("-inf")):      # NaN o infinito
        return None
    return int(round(f))
 
 
def a_texto(valor, largo):
    s = str(valor).strip() if valor is not None else ""
    return s[:largo] if s else None
 
 
def _idx_de(tag):
    """CARRIER_DB[37].Location -> 37"""
    return int(tag.split("[")[1].split("]")[0])
 
 
def _leer_lotes(plc, tags):
    """Lee en lotes; devuelve {tag: valor} solo de lecturas sin error."""
    out = {}
    for i in range(0, len(tags), CARRITOS_LOTE):
        res = plc.read(*tags[i:i + CARRITOS_LOTE])
        for r in (res if isinstance(res, list) else [res]):
            if r and r.error is None:
                out[r.tag] = r.value
    return out
 
 
def _campos_job(jb):
    # Los nombres de los miembros del UDT se buscan sin distinguir mayusculas
    # (JOB, Job o job funcionan igual), como hace el PLC.
    jb = {str(k).upper(): v for k, v in (jb or {}).items()}
    job  = a_texto(jb.get("JOB"), 20)
    item = a_texto(jb.get("ITEM"), 60)
    dwg  = a_texto(jb.get("DWG"), 30)
    rev  = a_texto(jb.get("REV"), 10)
    qty_s = a_int(jb.get("QTY_S"))
    qty   = a_int(jb.get("QTY"))
 
    partes = str(jb.get("JOB_DATA") or "").split("#")
    if len(partes) == 5:
        job  = a_texto(partes[0], 20) or job
        item = a_texto(partes[1], 60) or item
        dwg  = a_texto(partes[2], 30) or dwg
        rev  = a_texto(partes[3], 10) or rev
        if a_int(partes[4]) is not None:
            qty_s = a_int(partes[4])
 
    return job, item, dwg, rev, qty_s, qty
 
 
def _tiene_job(pp):
    """True si el elemento de PartParameters trae job o item."""
    if not isinstance(pp, dict):
        return False
    job, item = _campos_job(pp)[:2]
    return bool(job or item)


def _elegir_pp(pps):
    """
    De la lista PartParameters toma el PRIMER elemento que trae job o item.
    Si [0] trae job, es el mismo resultado de siempre. Si [0] viene vacio y el job
    esta en [1], [2]..., ya no se pierde. Devuelve (elemento, indice).
    """
    if isinstance(pps, dict):
        return pps, 0
    lista = [x for x in (pps or [])]
    for j, x in enumerate(lista):
        if _tiene_job(x):
            return x, j
    return (lista[0] if lista and isinstance(lista[0], dict) else {}), 0


def _huella(valores):
    crudo = "|".join("" if v is None else str(v) for v in valores)
    return hashlib.md5(crudo.encode()).hexdigest()
 
 
# ------------------------------------------------------------------ barrido
 
class LecturaArregloError(Exception):
    """El PLC no devolvio el arreglo completo (no es error de comunicacion)."""


def _vals_carrito(location, reader, dwell, job_udt):
    """
    Arma la lista de valores de un carrito ACTIVO:
    [Estado, Location, ReaderData, Dwell0, DwellTodos, Job, Item, Dwg,
     Rev, QtyS, Qty]. Igual en ambos modos, asi la huella no cambia al
    pasar de un modo a otro.
    """
    dw = list(dwell or [])[:5]
    jb = job_udt if isinstance(job_udt, dict) else {}
    return ["ACTIVO",
            a_int(location),
            a_int(reader),
            float(dw[0]) if dw else None,
            ";".join(str(x) for x in dw) if dw else None,
            *_campos_job(jb)]


def _recordar(filas, numeros, omitir=()):
    """Guarda la ultima lectura buena de cada posicion (antes de reubicar por numero)."""
    for i in range(CARRITOS_TOTAL):
        if i in omitir:
            continue
        PREVIOS[i] = list(filas.get(i) or INACTIVO)
        if i in numeros:
            PREVIOS_NUM[i] = numeros[i]


def _armar_barrido(filas, numeros=None, omitir=()):
    """
    {posicion: vals} de los activos -> {fila_base: (vals, huella)} de los 200.
    numeros = {posicion: Carrier_Number}. Siempre se revisa si el Carrier_Number
    coincide con la posicion (para avisar); con CLAVE_CARRITO = "numero" ademas se
    usa el Carrier_Number como fila de la base.
    """
    numeros = numeros or {}
    AVISOS["distintos"] = [(i, n) for i, n in sorted(numeros.items())
                           if i in filas and n is not None and n != i]
    AVISOS["descartados"] = []
    if CLAVE_CARRITO == "numero":
        por_numero, vistos = {}, set()
        for i, vals in filas.items():
            n = numeros.get(i, i)
            if n is None or not (0 <= n < CARRITOS_TOTAL) or n in vistos:
                AVISOS["descartados"].append((i, n))   # fuera de rango o repetido
                continue
            vistos.add(n)
            por_numero[n] = vals
        filas = por_numero
    barrido = {}
    for i in range(CARRITOS_TOTAL):
        if CLAVE_CARRITO == "posicion" and i in omitir:
            continue                      # no se pudo leer y no hay valor anterior: no se toca
        vals = filas.get(i) or list(INACTIVO)
        barrido[i] = (vals, _huella(vals))
    return barrido


def barrer_arreglo(plc):
    """
    Modo "arreglo": lee CARRIER_DB[0]{200} en una sola llamada. pycomm3
    devuelve una lista de 200 dicts (un dict por carrito, con los miembros
    del UDT). Los nombres de los miembros se comparan sin distinguir
    mayusculas, igual que en el PLC.
    """
    tag = f"{CARRITOS_CV}CARRIER_DB[0]{{{CARRITOS_TOTAL}}}"
    r = plc.read(tag)
    if r is None or r.error is not None:
        raise LecturaArregloError(r.error if r is not None else "sin respuesta")
    if not isinstance(r.value, list) or len(r.value) != CARRITOS_TOTAL:
        raise LecturaArregloError(f"se esperaban {CARRITOS_TOTAL} carritos, "
                                  f"llego {type(r.value).__name__}")

    filas, numeros, otro = {}, {}, []
    for i, carrito in enumerate(r.value):
        if not isinstance(carrito, dict):
            raise LecturaArregloError(f"CARRIER_DB[{i}] no es un UDT")
        c = {k.lower(): v for k, v in carrito.items()}
        if not c.get("carrier_number"):
            continue                                  # slot vacio -> INACTIVO
        numeros[i] = a_int(c.get("carrier_number"))
        pp, j = _elegir_pp(c.get("partparameters"))   # primer elemento con job
        if j:
            otro.append((i, j))
        filas[i] = _vals_carrito(c.get("location"), c.get("reader_data"),
                                 c.get("dwell_time_real"), pp)
    AVISOS["otro_elemento"] = otro
    _recordar(filas, numeros)
    return _armar_barrido(filas, numeros)


def barrer_tags(plc):
    """
    Modo "tags" (el de siempre): lee Carrier_Number de los 200 y despues
    Location, Reader_Data, DWELL_TIME_REAL{5} y PartParameters[0] solo de
    los activos, en lotes.
    """
    nums = _leer_lotes(plc, [f"{CARRITOS_CV}CARRIER_DB[{i}].Carrier_Number"
                             for i in range(CARRITOS_TOTAL)])
    activos = sorted(_idx_de(t) for t, v in nums.items() if v)
    AVISOS["otro_elemento"] = []
    # Posiciones cuyo Carrier_Number no se pudo leer (error de lectura, no "vacio").
    sin_leer = [i for i in range(CARRITOS_TOTAL)
                if f"{CARRITOS_CV}CARRIER_DB[{i}].Carrier_Number" not in nums]

    datos = {}
    if activos:
        for tag, val in _leer_lotes(
                plc, [f"{CARRITOS_CV}CARRIER_DB[{i}].{c}"
                      for i in activos for c in CARRITOS_CAMPOS]).items():
            datos.setdefault(_idx_de(tag), {})[tag.split(".")[-1]] = val

        for tag, val in _leer_lotes(
                plc, [f"{CARRITOS_CV}CARRIER_DB[{i}].DWELL_TIME_REAL{{5}}"
                      for i in activos]).items():
            datos.setdefault(_idx_de(tag), {})["_dwell"] = val

        for tag, val in _leer_lotes(
                plc, [f"{CARRITOS_CV}CARRIER_DB[{i}].PartParameters[0]"
                      for i in activos]).items():
            datos.setdefault(_idx_de(tag), {})["_job_leido"] = True
            if isinstance(val, dict):
                datos[_idx_de(tag)]["_job"] = val

        # Si [0] no trae job, se revisan [1]..[PP_EXTRA] (si no existen, el PLC
        # contesta con error y simplemente se ignoran).
        otro = []
        sin_job = [i for i in activos if not _tiene_job(datos.get(i, {}).get("_job"))]
        for j in range(1, PP_EXTRA + 1):
            if not sin_job:
                break
            leidos = _leer_lotes(plc, [f"{CARRITOS_CV}CARRIER_DB[{i}].PartParameters[{j}]"
                                       for i in sin_job])
            for tag, val in leidos.items():
                i = _idx_de(tag)
                if _tiene_job(val):
                    datos.setdefault(i, {})["_job"] = val
                    otro.append((i, j))
            sin_job = [i for i in sin_job if not _tiene_job(datos.get(i, {}).get("_job"))]
        AVISOS["otro_elemento"] = otro

    # Si una lectura fallo, se conserva el ultimo valor bueno en vez de escribir NULL.
    filas, fallidas = {}, 0
    for i in activos:
        d = datos.get(i, {})
        vals = _vals_carrito(d.get("Location"), d.get("Reader_Data"), d.get("_dwell"), d.get("_job"))
        prev = PREVIOS.get(i)
        if prev and prev[0] == "ACTIVO":
            if "Location" not in d:
                vals[1] = prev[1]; fallidas += 1
            if "Reader_Data" not in d:
                vals[2] = prev[2]; fallidas += 1
            if "_dwell" not in d:
                vals[3], vals[4] = prev[3], prev[4]; fallidas += 1
            if not d.get("_job_leido"):
                vals[5:11] = prev[5:11]; fallidas += 1
        filas[i] = vals
    numeros = {i: a_int(nums.get(f"{CARRITOS_CV}CARRIER_DB[{i}].Carrier_Number")) for i in activos}

    # Carrier_Number sin leer: se deja el carrito como estaba. Si nunca se habia
    # leido, no se toca su fila en la base.
    omitir = set()
    for i in sin_leer:
        prev = PREVIOS.get(i)
        fallidas += 1
        if prev is None:
            omitir.add(i)
        elif prev[0] == "ACTIVO":
            filas[i] = list(prev)
            numeros[i] = PREVIOS_NUM.get(i, i)
    AVISOS["fallidas"] += fallidas
    _recordar(filas, numeros, omitir)
    return _armar_barrido(filas, numeros, omitir)


def barrer_carritos(plc, estado):
    """
    Lee los 200 carritos con el modo activo (estado["modo"]). Si el modo
    "arreglo" falla por algo que no es de comunicacion, cambia a "tags".
    Los errores de comunicacion se propagan para que main() reconecte.
    """
    if estado["modo"] == "arreglo":
        try:
            return barrer_arreglo(plc)
        except LecturaArregloError as e:
            print(f"    Lectura del arreglo completo no disponible ({e}). "
                  f"Cambio a lectura por tags.")
            estado["modo"] = "tags"
    return barrer_tags(plc)


def tamano_arreglo(plc):
    """Bytes que ocupa CARRIER_DB en el PLC (None si no se puede saber)."""
    try:
        nombre = f"{CARRITOS_CV}CARRIER_DB".lower()
        info = next(v for k, v in plc.tags.items() if k.lower() == nombre)
        tam_udt = info["data_type"]["template"]["structure_size"]
        return tam_udt * CARRITOS_TOTAL, tam_udt
    except Exception:
        return None


def detectar_cambios(barrido, ultima_huella, ts):
    """
    Compara el barrido actual contra la ultima Huella conocida de cada
    carrito. Devuelve (cambios_para_sql, resumen) donde:
      - cambios_para_sql: lista de tuplas listas para SQL_CARRITOS
      - resumen: lista de (indice, estado_nuevo) que cambiaron
    NO actualiza 'ultima_huella': eso se hace solo despues de que el
    UPDATE se confirmo (ver confirmar_huellas), para no perder un cambio
    si falla SQL.
    """
    cambios = []
    resumen = []
    for i, (vals, h) in barrido.items():
        if ultima_huella.get(i) == h:
            continue                     # sin cambios: no se toca SQL
        cambios.append(tuple(vals) + (h, ts, ts, i, h))
        resumen.append((i, vals[0]))
    return cambios, resumen


def confirmar_huellas(barrido, resumen, ultima_huella):
    for i, _ in resumen:
        ultima_huella[i] = barrido[i][1]


# --------------------------------------------------------------------- main
 
def abrir_plc(ip, slot):
    plc = LogixDriver(f"{ip}/{slot}")
    plc.open()
    plc.get_tag_list(program="*")   # necesario para leer tags de programa
    return plc
 
 
def reconectar_plc(ip, slot, intentos=5):
    for i in range(1, intentos + 1):
        try:
            plc = abrir_plc(ip, slot)
            print("    PLC reconectado.")
            return plc
        except Exception as e:
            espera = min(30, i * 5)
            print(f"    Reintento {i}/{intentos} fallo ({e}). Esperando {espera}s...")
            time.sleep(espera)
    return None
 
 
def imprimir_avisos(ahora):
    """Avisos del ultimo barrido sobre posiciones y PartParameters."""
    d = AVISOS["distintos"]
    if d:
        ej = ", ".join(f"pos {i}=#{n}" for i, n in d[:6])
        clave = ("la base usa la POSICION" if CLAVE_CARRITO == "posicion"
                 else "la base usa el Carrier_Number")
        print(f"[{ahora:%H:%M:%S}] AVISO: {len(d)} carritos con Carrier_Number distinto "
              f"de su posicion en CARRIER_DB ({ej}{' ...' if len(d) > 6 else ''}); {clave}.")
    o = AVISOS["otro_elemento"]
    if o:
        ej = ", ".join(f"#{i}[{j}]" for i, j in o[:6])
        print(f"[{ahora:%H:%M:%S}] Nota: {len(o)} carritos traen el job en otro elemento de "
              f"PartParameters ({ej}{' ...' if len(o) > 6 else ''}); se toma ese.")
    f = AVISOS["fallidas"]
    if f:
        print(f"[{ahora:%H:%M:%S}] Nota: {f} lecturas del PLC fallaron desde el ultimo aviso; "
              f"se conservo el ultimo valor bueno (no se escribio NULL).")
        AVISOS["fallidas"] = 0
    x = AVISOS["descartados"]
    if x:
        ej = ", ".join(f"pos {i}=#{n}" for i, n in x[:6])
        print(f"[{ahora:%H:%M:%S}] AVISO: {len(x)} carritos sin fila en la base "
              f"(Carrier_Number fuera de 0-{CARRITOS_TOTAL - 1} o repetido): {ej}")


def main():
    print("Conectando a PostgreSQL...")
    conn = conectar_sql()
    maquina = elegir_conveyor(conn)

    print(f"Abriendo PLC {maquina['Ip']}/{maquina['Slot']}...")
    try:
        plc = abrir_plc(maquina["Ip"], maquina["Slot"])
    except Exception as e:
        sys.exit(f"No se pudo abrir el PLC: {e}")
 
    estado = {"modo": MODO_LECTURA}
    tam = tamano_arreglo(plc)
    if tam:
        print(f"CARRIER_DB: {CARRITOS_TOTAL} x {tam[1]} bytes = "
              f"{tam[0] / 1024:.1f} KB por barrido en modo arreglo.")
    print(f"Vigilando {CARRITOS_TOTAL} carritos cada {CARRITOS_POLL_S}s "
          f"(modo de lectura: {estado['modo']}). Solo se actualiza en SQL lo que cambia.")
    print("(Ctrl+C para detener)\n")
 
    ultima_huella = {}       # indice -> huella del ultimo valor guardado
    total_updates = 0
    primer_barrido = True
    heartbeat = time.monotonic()
    ultima_resync = time.monotonic()
    readers = {}             # fila -> reader del barrido anterior
    pendientes = {}          # fila -> [momentos (monotonic) en que toca verificarla]
    estado_sync = {}         # {"funcion": False} si falta el script 09
    estado_cierre = {}       # {"funcion": False} si falta el script 12
    ultimo_cierre = time.monotonic() - CIERRE_S + 60   # primera revision al minuto de arrancar
    # Metricas del ultimo minuto (se imprimen en el heartbeat):
    #   - tiempo de lectura del PLC: si se acerca a CARRITOS_POLL_S, el PLC
    #     es el cuello de botella y el pulso real es mas lento que el configurado.
    #   - filas escritas: si casi todos los carritos activos cambian en cada
    #     barrido, algun campo de la huella cambia solo (p. ej. un timer).
    t_plc = []
    filas_min = 0
 
    try:
        while True:
            inicio = time.monotonic()
            ahora = datetime.now().astimezone()   # con zona horaria para TIMESTAMPTZ
 
            # --- leer PLC (con reconexion) ---
            try:
                barrido = barrer_carritos(plc, estado)
                t_plc.append(time.monotonic() - inicio)
            except Exception as e:
                print(f"[{ahora:%H:%M:%S}] Error de PLC: {e}. Reconectando...")
                try:
                    plc.close()
                except Exception:
                    pass
                plc = reconectar_plc(maquina["Ip"], maquina["Slot"])
                if plc is None:
                    print("    No se pudo reconectar. Saliendo.")
                    break
                estado["modo"] = MODO_LECTURA     # reintenta el modo configurado
                continue
 
            cambios, resumen = detectar_cambios(barrido, ultima_huella, ahora)
 
            if cambios:
                try:
                    n = actualizar_cambios(conn, cambios)
                except Exception as e:
                    print(f"[{ahora:%H:%M:%S}] Error de SQL: {e}. Reconectando...")
                    try:
                        conn.close()
                    except Exception:
                        pass
                    try:
                        conn = conectar_sql()
                        n = actualizar_cambios(conn, cambios)
                    except Exception as e2:
                        # Sin confirmar huellas: el siguiente barrido reintenta.
                        print(f"    Sigue fallando SQL ({e2}). Reintento en el siguiente barrido.")
                        time.sleep(CARRITOS_POLL_S)
                        continue

                confirmar_huellas(barrido, resumen, ultima_huella)
                total_updates += n
                if not primer_barrido:
                    filas_min += n
                if primer_barrido:
                    print(f"[{ahora:%H:%M:%S}] Primer barrido: {len(cambios)} carritos "
                          f"revisados, {n} actualizados en carriers_conveyor.")
                    imprimir_avisos(ahora)
                else:
                    detalle = ", ".join(f"#{i}->{estado}" for i, estado in resumen[:10])
                    extra = "..." if len(resumen) > 10 else ""
                    print(f"[{ahora:%H:%M:%S}] {n} carritos cambiaron: "
                          f"{detalle}{extra}")
 
            # Cambios de reader: se programa la verificacion del carrito a los
            # VERIFICAR_S segundos (2, 10 y 30), por si el PLC escribe el job, item,
            # dwg, rev o qty un poco despues de que el carrito pasa por el reader.
            ahora_m = time.monotonic()
            for i, (vals, _) in barrido.items():
                r_nuevo = vals[2]
                if not primer_barrido and vals[0] == "ACTIVO" and readers.get(i) != r_nuevo:
                    pendientes[i] = [ahora_m + s for s in VERIFICAR_S]
                readers[i] = r_nuevo
            toca = sorted(i for i, t in pendientes.items() if t and t[0] <= ahora_m and i in barrido)
            if toca:
                try:
                    n_cat, eventos = verificar_carritos(conn, barrido, toca, ahora, estado_sync)
                    for i in toca:
                        ultima_huella[i] = barrido[i][1]
                    if n_cat:
                        total_updates += n_cat
                        print(f"[{ahora:%H:%M:%S}] Verificacion: {n_cat} carritos corregidos en el "
                              f"catalogo ({', '.join(f'#{i}' for i in toca[:10])}).")
                    for i, ev, antes, despues in eventos:
                        print(f"[{ahora:%H:%M:%S}] Verificacion: evento {ev} del carrito #{i} "
                              f"actualizado: {antes}  ->  {despues}")
                except Exception as e:
                    print(f"[{ahora:%H:%M:%S}] No se pudo verificar ({e}).")
                finally:
                    for i in toca:                      # siguiente verificacion de cada carrito
                        pendientes[i].pop(0)
                        if not pendientes[i]:
                            del pendientes[i]

            primer_barrido = False

            # Cada CIERRE_S: cierra los eventos atorados (abiertos hace mas de
            # HORAS_CIERRE_AUTOMATICO) que ya no se cierran solos porque el carrito
            # no vuelve a pasar por un reader de carga.
            if time.monotonic() - ultimo_cierre >= CIERRE_S:
                ultimo_cierre = time.monotonic()
                try:
                    cerrados = cerrar_eventos_viejos(conn, estado_cierre)
                    if cerrados:
                        ej = ", ".join(f"#{c} ({h} h)" for _, c, h in cerrados[:8])
                        print(f"[{ahora:%H:%M:%S}] Cierre automatico: {len(cerrados)} eventos abiertos hace mas de "
                              f"{HORAS_CIERRE_AUTOMATICO} h quedaron INCOMPLETO: {ej}{' ...' if len(cerrados) > 8 else ''}")
                except Exception as e:
                    print(f"[{ahora:%H:%M:%S}] No se pudieron cerrar eventos atorados ({e}).")

            # Cada RESYNC_S se compara el PLC con lo que de verdad hay en la base,
            # dato por dato, y se corrige cualquier fila que no coincida (por
            # ejemplo si alguien la cambio a mano). Si todo coincide no escribe nada.
            if time.monotonic() - ultima_resync >= RESYNC_S:
                ultima_resync = time.monotonic()
                try:
                    n = resincronizar(conn, barrido, ahora)
                    if n:
                        total_updates += n
                        print(f"[{ahora:%H:%M:%S}] Resincronizacion: {n} carritos no "
                              f"coincidian con el PLC y se corrigieron en la base.")
                    for i, (_, h) in barrido.items():
                        ultima_huella[i] = h
                except Exception as e:
                    print(f"[{ahora:%H:%M:%S}] No se pudo resincronizar ({e}); se reintenta despues.")
 
            # heartbeat cada 60s aunque no haya cambios (util en modo servicio)
            if time.monotonic() - heartbeat >= 60:
                if t_plc:
                    prom, maxi = sum(t_plc) / len(t_plc), max(t_plc)
                    aviso = "  << PLC lento" if maxi > CARRITOS_POLL_S else ""
                    plc_txt = f"lectura PLC prom {prom:.2f}s / max {maxi:.2f}s{aviso}"
                else:
                    plc_txt = "sin lecturas"
                activos = sum(1 for v, _ in barrido.values() if v[0] == "ACTIVO")
                print(f"[{ahora:%H:%M:%S}] activo... {len(t_plc)} barridos ({estado['modo']}), {plc_txt}, "
                      f"{filas_min} filas escritas, {activos} carritos activos "
                      f"(updates totales: {total_updates})")
                imprimir_avisos(ahora)
                t_plc.clear()
                filas_min = 0
                heartbeat = time.monotonic()
 
            resto = CARRITOS_POLL_S - (time.monotonic() - inicio)
            if resto > 0:
                time.sleep(resto)
 
    except KeyboardInterrupt:
        print(f"\nDetenido por el usuario. Updates totales: {total_updates}")
    finally:
        try:
            plc.close()
        except Exception:
            pass
        try:
            conn.close()
        except Exception:
            pass
 
 
# ------------------------------------------------------------------ prueba

def probar():
    """
    Modo prueba (iniciar_monitor.bat probar  /  instalar_monitor.bat):
    revisa la conexion a la base, los datos del PLC y la conexion al PLC.
    NO escribe nada en la base. Devuelve 0 si todo esta bien, 1 si algo falla.
    """
    print("=" * 64)
    print(" PRUEBA DEL MONITOR  (solo revisa; no escribe nada en la base)")
    print("=" * 64)
    print(f" Servidor : {HOST}:{PORT}   base: {DATABASE}   usuario: {USER}")

    # 1) base de datos
    print("\n[1/3] Conexion a la base de datos...")
    try:
        conn = conectar_sql()
        n = conn.execute("SELECT count(*) AS n FROM carriers_conveyor").fetchone()["n"]
        conn.commit()
        print(f"      OK: se conecto y ve {n} carritos.")
    except SystemExit as e:
        print(f"      ERROR: {e.code}")
        return 1
    except Exception as e:
        print(f"      ERROR: {e}")
        print("      Revisa PG_HOST, PG_PORT, PG_BASE, PG_USUARIO y PG_PASSWORD")
        print("      en la seccion CONFIGURACION de Carritos_Monitor_pg.py.")
        return 1

    # 2) datos del PLC en la tabla maquinas
    print("\n[2/3] Datos del PLC en la tabla maquinas...")
    if CONVEYOR_MAQUINA_ID is None:
        print("      ERROR: CONVEYOR_MAQUINA_ID esta vacio en la seccion CONFIGURACION.")
        return 1
    try:
        maquina = elegir_conveyor(conn)
    except SystemExit as e:
        print(f"      ERROR: {e.code}")
        print("      Revisa CONVEYOR_MAQUINA_ID (seccion CONFIGURACION) y la tabla maquinas.")
        return 1
    finally:
        conn.close()
    ip, slot = maquina["Ip"], maquina["Slot"]
    print(f"      OK: MaquinaID {CONVEYOR_MAQUINA_ID} -> PLC {ip}, slot {slot}.")

    # 3) PLC
    print(f"\n[3/3] Conexion al PLC {ip} (puerto 44818)...")
    try:
        socket.create_connection((ip, 44818), timeout=5).close()
    except OSError as e:
        print(f"      ERROR: no responde ({e}).")
        print("      Revisa la IP del PLC en la tabla maquinas y que esta compu llegue a su red.")
        return 1
    try:
        plc = abrir_plc(ip, slot)
        r = plc.read(f"{CARRITOS_CV}CARRIER_DB[0].Carrier_Number")
        plc.close()
        if r is None or r.error:
            print(f"      AVISO: el PLC responde, pero no pude leer CARRIER_DB ({getattr(r, 'error', 'sin respuesta')}).")
            print("      Revisa el slot en la tabla maquinas.")
            return 1
        print("      OK: el PLC responde y se pudo leer CARRIER_DB.")
    except Exception as e:
        print(f"      ERROR al hablar con el PLC: {e}")
        print("      Revisa el slot en la tabla maquinas.")
        return 1

    print("\n" + "=" * 64)
    print(" TODO LISTO: el monitor puede conectarse a la base y al PLC.")
    print("=" * 64)
    return 0



# ------------------------------------------------------------ diagnostico

def _corto(valor, largo=100):
    txt = repr(valor)
    return txt if len(txt) <= largo else txt[:largo] + "..."


def diagnostico(cuantos=3):
    """
    Modo diagnostico (diagnostico.bat): muestra lo que el PLC trae en
    PartParameters[0] de los primeros carritos activos, y lo que el monitor
    entiende de eso (job, item, dwg, rev, qty_s, qty). NO escribe en la base.
    """
    print("=" * 64)
    print(" DIAGNOSTICO DE JOB  (solo lee el PLC; no escribe nada en la base)")
    print("=" * 64)
    try:
        conn = conectar_sql()
        maquina = elegir_conveyor(conn)
        conn.close()
    except SystemExit as e:
        print(f"ERROR: {e.code}")
        return 1
    except Exception as e:
        print(f"ERROR al conectar a la base: {e}")
        print("Corre primero instalar_monitor.bat para revisar la conexion.")
        return 1
    ip, slot = maquina["Ip"], maquina["Slot"]
    print(f"PLC {ip}, slot {slot}. Conectando...")
    try:
        plc = abrir_plc(ip, slot)
    except Exception as e:
        print(f"ERROR al conectar al PLC: {e}")
        return 1
    try:
        nums = _leer_lotes(plc, [f"{CARRITOS_CV}CARRIER_DB[{i}].Carrier_Number"
                                 for i in range(CARRITOS_TOTAL)])
        activos = sorted(_idx_de(t) for t, v in nums.items() if v)
        print(f"Carritos activos (Carrier_Number distinto de 0): {len(activos)} de {CARRITOS_TOTAL}")
        if not activos:
            print("No hay carritos activos: por eso todo sale NULL.")
            return 0
        muestra = activos[:cuantos]
        print(f"Revisando los carritos {muestra}\n")

        for i in muestra:
            tag = f"{CARRITOS_CV}CARRIER_DB[{i}].PartParameters[0]"
            print("-" * 64)
            print(f"CARRIER_DB[{i}].PartParameters[0]")
            r = plc.read(tag)
            if r is None or r.error:
                print(f"   ERROR al leer: {getattr(r, 'error', 'sin respuesta')}")
                continue
            if not isinstance(r.value, dict):
                print(f"   No es un UDT; llego {type(r.value).__name__}: {_corto(r.value)}")
                continue
            print("   Miembros que manda el PLC:")
            for k, v in r.value.items():
                print(f"     {k!s:<14} = {_corto(v)}")
            job, item, dwg, rev, qty_s, qty = _campos_job(r.value)
            print("   Lo que guarda el monitor:")
            print(f"     job={job!r}  item={item!r}  dwg={dwg!r}  rev={rev!r}  qty_s={qty_s!r}  qty={qty!r}")

        print("-" * 64)
        print("Modo arreglo (lectura completa de CARRIER_DB):")
        r = plc.read(f"{CARRITOS_CV}CARRIER_DB[0]{{{CARRITOS_TOTAL}}}")
        if r is None or r.error or not isinstance(r.value, list):
            print(f"   No disponible ({getattr(r, 'error', 'sin respuesta')}); el monitor usa modo tags.")
        else:
            c = {str(k).lower(): v for k, v in r.value[muestra[0]].items()}
            pp = c.get("partparameters")
            print(f"   CARRIER_DB[{muestra[0]}] trae: {', '.join(r.value[muestra[0]].keys())}")
            print(f"   PartParameters es {type(pp).__name__}"
                  + (f" con {len(pp)} elementos" if isinstance(pp, list) else ""))
            if isinstance(pp, list):
                pp = pp[0] if pp else None
            print(f"   Lo que guarda el monitor: {_campos_job(pp if isinstance(pp, dict) else {})}")
    finally:
        plc.close()
    print("=" * 64)
    return 0


if __name__ == "__main__":
    if "--probar" in sys.argv:
        sys.exit(probar())
    if "--diagnostico" in sys.argv:
        sys.exit(diagnostico())
    main()