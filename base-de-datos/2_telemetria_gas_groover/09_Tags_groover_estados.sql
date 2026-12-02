-- =====================================================================================================
-- 09_Tags_groover_estados.sql  ·  Da de alta en telemetria.tags los tags de la Groover 1 (máquina 2)
-- para calcular su estado SIN los focos (opción 1: todo BOOL · opción 2: número de paso).
--
-- Cómo correrlo: DBeaver, conexión "conveyor", como postgres, en Auto-commit, Alt + X (todo el script).
--   PASO 1 (solo lee)  muestra cómo están dados de alta los tags de la Groover hoy.
--   PASO 2 (CAMBIA)    agrega los tags que falten. Cada tag nuevo COPIA la configuración del foco verde
--                      (DO_Stacklight_Green: tipo, vigencia, activo, etc.); solo cambia el nombre y el código.
--                      No toca los tags que ya existen. Se puede volver a correr.
--   PASO 3 (solo lee)  muestra los tags nuevos y si ya llegaron lecturas.
--
-- ANTES DE CORRERLO: confirma en Studio 5000 los nombres que dicen <miembro> (lista de abajo).
--   Los renglones que todavía digan <miembro> NO se dan de alta (salen en un NOTICE como «falta el nombre»).
--   Ojo: de un AOI solo se pueden leer desde fuera sus PARÁMETROS con External Access = Read Only o
--   Read/Write; sus tags locales no. En un UDT se lee cualquier miembro.
-- =====================================================================================================

-- PASO 1 · así están hoy los tags de la Groover 1 (solo lee)
SELECT * FROM telemetria.tags WHERE maquina_id = 2 ORDER BY tag_id;

-- PASO 2 · alta de los tags que falten (CAMBIA DATOS)
DO $$
DECLARE
    maq       int  := 2;                       -- Groover 1
    plantilla text := 'DO_Stacklight_Green';   -- tag BOOL del que se copia la configuración
    plantilla_num text := '';                  -- tag NUMÉRICO (DINT) ya dado de alta del que se copia el paso; '' = usa el foco
    -- nombre en el PLC (EDITA los <miembro>) · código para la base · para qué sirve
    lista text[][] := ARRAY[
        ['Sys_SecondToggle',                        'heartbeat',          'Opción 1 y 2: latido del PLC (cambia cada segundo)'],
        ['DI_HydMotorStarter_FBK.<miembro>',        'bomba_hidraulica',           'Opción 1 y 2: bomba hidráulica encendida (salida del aoi_EV_Debounce)'],
        ['Sta_Machine.<miembro>',                   'falla_general',           'Opción 1 y 2: falla general (bit de falla del udt_Station)'],
        ['Seq_Cycle.<miembro>',                     'ciclo_activo',           'Opción 1: en ciclo automático (bit de activo del aoi_EV_Sequence)'],
        ['Step_WaitingForPart.<miembro>',           'esperando_pieza',    'Opción 1: esperando pieza (bit de activo del udt_Step)'],
        ['Step_CurrentStep.<miembro>',              'paso_actual',            'Opción 2: número de paso actual (o el de Seq_Cycle)'],
        ['FinishedConveyorFull',                    'salida_llena',    'Opcional: transportador de salida lleno'],
        ['SAF_SafetyOK',                            'seguridad_ok',       'Respaldo de la falla: 0 = paro de emergencia o puertas abiertas'],
        ['ALM_HydPumpLoss',                         'alm_bomba',       'Respaldo de la falla: alarma de bomba hidráulica'],
        ['ALM_FeedConveyorAlignment',               'alm_alineacion',  'Respaldo de la falla: alarma de alineación de la entrada'],
        ['ALM_MachineGuidesMismatch',               'alm_guias',       'Respaldo de la falla: alarma de guías']
    ];
    rel      regclass := 'telemetria.tags'::regclass;
    id_plant int;
    cols     text;
    vals     text;
    hay_cod  boolean;
    hay_desc boolean;
    otros    text;
    i        int;
    n_alta   int := 0;
    id_usar  int;
    id_num   int;
BEGIN
    SELECT tag_id INTO id_plant FROM telemetria.tags
     WHERE maquina_id = maq AND upper(btrim(nombre_tag_plc)) = upper(plantilla) ORDER BY tag_id LIMIT 1;
    IF id_plant IS NULL THEN
        RAISE EXCEPTION 'No encontré el tag plantilla % de la máquina %. Cambia "plantilla" por un tag BOOL que ya exista en esa máquina.', plantilla, maq;
    END IF;

    hay_cod  := EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = rel AND attname = 'codigo' AND attnum > 0 AND NOT attisdropped);
    hay_desc := EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = rel AND attname = 'descripcion' AND attnum > 0 AND NOT attisdropped);

    -- Columnas que se copian de la plantilla: todas, menos el id (lo pone la base), las calculadas y las que se escriben aquí.
    SELECT string_agg(quote_ident(a.attname), ', ' ORDER BY a.attnum),
           string_agg('p.' || quote_ident(a.attname), ', ' ORDER BY a.attnum)
      INTO cols, vals
      FROM pg_attribute a
      LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
     WHERE a.attrelid = rel AND a.attnum > 0 AND NOT a.attisdropped
       AND a.attidentity = '' AND a.attgenerated = ''
       AND coalesce(pg_get_expr(d.adbin, d.adrelid), '') NOT LIKE 'nextval(%'
       AND a.attname NOT IN ('tag_id', 'nombre_tag_plc', 'codigo', 'descripcion');

    -- Aviso: columnas que parecen de tipo de dato (el paso es un número, no un BOOL)
    SELECT string_agg(attname, ', ') INTO otros FROM pg_attribute
     WHERE attrelid = rel AND attnum > 0 AND NOT attisdropped AND (attname ILIKE '%tipo%' OR attname ILIKE '%type%');
    IF otros IS NOT NULL THEN
        RAISE NOTICE 'telemetria.tags tiene columna(s) de tipo: %. Si plantilla_num está vacía, el paso copia el tipo del foco (BOOL): revisa en el PASO 3 que Step_CurrentStep quede como número (DINT).', otros;
    END IF;

    FOR i IN 1 .. array_length(lista, 1) LOOP
        IF position('<' IN lista[i][1]) > 0 THEN
            RAISE NOTICE 'Falta el nombre (no se dio de alta): % — %', lista[i][1], lista[i][3];
            CONTINUE;
        END IF;
        IF EXISTS (SELECT 1 FROM telemetria.tags WHERE maquina_id = maq AND upper(btrim(nombre_tag_plc)) = upper(btrim(lista[i][1]))) THEN
            RAISE NOTICE 'Ya estaba: %', lista[i][1];
            CONTINUE;
        END IF;
        IF hay_cod AND EXISTS (SELECT 1 FROM telemetria.tags WHERE maquina_id = maq AND lower(btrim(codigo)) = lower(lista[i][2])) THEN
            RAISE NOTICE 'Ya hay un tag con el código % (no se duplica): %', lista[i][2], lista[i][1];
            CONTINUE;
        END IF;
        id_usar := id_plant;
        IF lista[i][2] = 'paso_actual' THEN
            SELECT tag_id INTO id_num FROM telemetria.tags WHERE upper(btrim(nombre_tag_plc)) = upper(btrim(plantilla_num)) ORDER BY tag_id LIMIT 1;
            IF id_num IS NOT NULL THEN id_usar := id_num; END IF;
        END IF;
        EXECUTE format('INSERT INTO telemetria.tags (nombre_tag_plc%s%s%s) SELECT $1%s%s%s FROM telemetria.tags p WHERE p.tag_id = $4',
                       CASE WHEN hay_cod  THEN ', codigo' ELSE '' END,
                       CASE WHEN hay_desc THEN ', descripcion' ELSE '' END,
                       CASE WHEN cols IS NOT NULL THEN ', ' || cols ELSE '' END,
                       CASE WHEN hay_cod  THEN ', $2' ELSE '' END,
                       CASE WHEN hay_desc THEN ', $3' ELSE '' END,
                       CASE WHEN vals IS NOT NULL THEN ', ' || vals ELSE '' END)
            USING btrim(lista[i][1]), lista[i][2], lista[i][3], id_usar;
        n_alta := n_alta + 1;
        RAISE NOTICE 'Dado de alta: %', lista[i][1];
    END LOOP;
    RAISE NOTICE 'Listo: % tag(s) nuevos en la máquina %.', n_alta, maq;
END $$;

-- PASO 3 · revisar (solo lee): los tags de la Groover y si ya llegaron lecturas
SELECT t.*,
       (SELECT count(*) FROM telemetria.datos d WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '1 hour') AS lecturas_ultima_hora,
       (SELECT max(d.ts) FROM telemetria.datos d WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '3 days') AS ultima_lectura,
       (SELECT d.valor FROM telemetria.datos d WHERE d.tag_id = t.tag_id AND d.ts > now() - interval '3 days' ORDER BY d.ts DESC LIMIT 1) AS ultimo_valor
  FROM telemetria.tags t
 WHERE t.maquina_id = 2
 ORDER BY t.tag_id;
-- Las lecturas llegan por lotes (cada ~10 min). Si después de 15 minutos un tag sigue en 0 lecturas:
--   el nombre no existe en el PLC (o es un tag local de un AOI), o el colector necesita reiniciarse para leer tags nuevos.
-- Para quitar un tag mal escrito SIN borrarlo:  UPDATE telemetria.tags SET activo = false WHERE tag_id = <id>;
