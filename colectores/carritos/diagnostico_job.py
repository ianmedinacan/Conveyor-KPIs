#!/usr/bin/env python3
"""
diagnostico_job.py - Diagnostico de job (lo lanza diagnostico.bat).

SOLO LEE el PLC y la base; no escribe nada. Usa la configuracion (servidor,
contrasena, MaquinaID) y las funciones de Carritos_Monitor_pg.py, que debe estar
en la misma carpeta. Se puede correr aunque el monitor este funcionando.

Busca por que un carrito sale sin job en carriers_conveyor:
  1. Carrier_Number distinto de la posicion en CARRIER_DB (la base usa la posicion).
  2. El job no esta en PartParameters[0] sino en otro elemento del arreglo.
  3. El PLC si trae job en [0] pero la base no lo tiene.
"""
import sys

import Carritos_Monitor_pg as m


def _dict_min(d):
    """Llaves en minusculas (el PLC no distingue mayusculas)."""
    return {str(k).lower(): v for k, v in d.items()} if isinstance(d, dict) else {}


def _lista_pp(c):
    """PartParameters de un carrito como lista de dicts (acepta uno solo o arreglo)."""
    pp = c.get("partparameters")
    if isinstance(pp, dict):
        return [pp]
    if isinstance(pp, list):
        return [x if isinstance(x, dict) else {} for x in pp]
    return []


def _job_de(pp):
    """Job que el monitor sacaria de un elemento de PartParameters (o None)."""
    return m._campos_job(pp)[0] if isinstance(pp, dict) else None


def _leer_todos(plc):
    """{indice: dict del UDT} de los 200. Primero en una llamada; si no, por lotes."""
    r = plc.read(f"{m.CARRITOS_CV}CARRIER_DB[0]{{{m.CARRITOS_TOTAL}}}")
    if r is not None and r.error is None and isinstance(r.value, list):
        return {i: _dict_min(v) for i, v in enumerate(r.value)}, "arreglo"
    out = {}
    tags = [f"{m.CARRITOS_CV}CARRIER_DB[{i}]" for i in range(m.CARRITOS_TOTAL)]
    for k in range(0, len(tags), 10):
        res = plc.read(*tags[k:k + 10])
        for x in (res if isinstance(res, list) else [res]):
            if x and x.error is None and isinstance(x.value, dict):
                out[int(x.tag.split("[")[-1].split("]")[0])] = _dict_min(x.value)
    return out, "tags"


def diagnostico():
    """
    Modo diagnostico (diagnostico.bat). SOLO LEE: no escribe nada en la base.
    Compara lo que tiene el PLC con lo que tiene carriers_conveyor para encontrar
    por que un carrito sale sin job en la base:
      1. Carrier_Number distinto de la posicion en CARRIER_DB (la base usa la posicion).
      2. El job no esta en PartParameters[0] sino en otro elemento del arreglo.
      3. El PLC si trae job en [0] pero la base no lo tiene.
    Al final se puede pedir el detalle de carritos especificos.
    """
    print("=" * 70)
    print(" DIAGNOSTICO DE JOB  (solo lee el PLC y la base; no escribe nada)")
    print("=" * 70)
    try:
        conn = m.conectar_sql()
        maquina = m.elegir_conveyor(conn)
        with conn.cursor() as cur:
            cur.execute("SELECT carrier_number, estado, reader_data, job, item, qty "
                        "FROM carriers_conveyor")
            base = {r[0]: r for r in cur.fetchall()}
        conn.close()
    except SystemExit as e:
        print(f"ERROR: {e.code}")
        return 1
    except Exception as e:
        print(f"ERROR al conectar a la base: {e}")
        return 1

    ip, slot = maquina["Ip"], maquina["Slot"]
    print(f"PLC {ip}, slot {slot}. Leyendo los {m.CARRITOS_TOTAL} carritos...")
    try:
        plc = m.abrir_plc(ip, slot)
    except Exception as e:
        print(f"ERROR al conectar al PLC: {e}")
        return 1

    try:
        todos, modo = _leer_todos(plc)
        print(f"Leidos {len(todos)} carritos (modo {modo}).\n")
        activos = [i for i in sorted(todos) if todos[i].get("carrier_number")]

        distinto_num, job_en_otro, base_sin_job, base_distinta = [], [], [], []
        con_job_0 = 0
        for i in activos:
            c = todos[i]
            num = m.a_int(c.get("carrier_number"))
            if num != i:
                distinto_num.append((i, num))
            pps = _lista_pp(c)
            job0 = _job_de(pps[0]) if pps else None
            if job0:
                con_job_0 += 1
            else:
                otros = [(j, _job_de(x)) for j, x in enumerate(pps[1:], start=1) if _job_de(x)]
                if otros:
                    job_en_otro.append((i, otros))
            fila = base.get(i)
            job_base = fila[3] if fila else None
            if job0 and not job_base:
                base_sin_job.append((i, job0))
            elif job0 and job_base and job0 != job_base:
                base_distinta.append((i, job0, job_base))

        def muestra(lista, n=12):
            return ", ".join(str(x) for x in lista[:n]) + (" ..." if len(lista) > n else "")

        print(f"Carritos activos en el PLC: {len(activos)}")
        print(f"  con job en PartParameters[0]: {con_job_0}")
        print(f"  sin job en PartParameters[0]: {len(activos) - con_job_0}")
        print()
        print("1) Carrier_Number distinto de su posicion en CARRIER_DB:"
              f" {len(distinto_num)}")
        if distinto_num:
            print("   (posicion, Carrier_Number): " + muestra(distinto_num))
            print("   OJO: la base guarda cada carrito en la fila de su POSICION.")
        print(f"2) Sin job en [0] pero CON job en otro elemento de PartParameters: {len(job_en_otro)}")
        if job_en_otro:
            print("   (posicion, [(elemento, job)]): " + muestra(job_en_otro, 8))
        print(f"3) El PLC trae job en [0] pero la base lo tiene vacio: {len(base_sin_job)}")
        if base_sin_job:
            print("   (carrito, job en PLC): " + muestra(base_sin_job))
            print("   (si el monitor esta corriendo, se corrige en su siguiente barrido)")
        if base_distinta:
            print(f"   Job distinto entre PLC y base: {muestra(base_distinta, 8)}")
        print()

        while True:
            try:
                txt = input("Numeros de carrito para ver el detalle (ej. 58,127) o Enter para salir: ")
            except EOFError:
                break
            nums = [m.a_int(x) for x in txt.replace(" ", "").split(",") if x]
            nums = [n for n in nums if n is not None]
            if not nums:
                break
            for n in nums:
                print("-" * 70)
                c = todos.get(n)
                print(f"Posicion CARRIER_DB[{n}]:")
                if c is None:
                    print("   no se pudo leer")
                else:
                    print(f"   Carrier_Number = {c.get('carrier_number')!r}   Location = {c.get('location')!r}"
                          f"   Reader_Data = {c.get('reader_data')!r}")
                    pps = _lista_pp(c)
                    print(f"   PartParameters: {len(pps)} elemento(s)")
                    for j, x in enumerate(pps):
                        llenos = {k: v for k, v in x.items() if v not in (None, "", 0, 0.0)}
                        if llenos or j == 0:
                            print(f"     [{j}] " + (", ".join(f"{k}={m._corto(v, 40)}" for k, v in llenos.items())
                                                   or "(vacio)"))
                    print(f"   El monitor guarda: {m._campos_job(pps[0] if pps else {})}")
                otra = [i for i in activos if m.a_int(todos[i].get("carrier_number")) == n and i != n]
                if otra:
                    print(f"   El carrito con Carrier_Number = {n} esta en la posicion {otra}")
                fila = base.get(n)
                if fila:
                    print(f"   En la base (carriers_conveyor, fila {n}): estado={fila[1]}, reader={fila[2]},"
                          f" job={fila[3]!r}, item={fila[4]!r}, qty={fila[5]!r}")
    finally:
        plc.close()
    print("=" * 70)
    return 0


if __name__ == "__main__":
    sys.exit(diagnostico())
