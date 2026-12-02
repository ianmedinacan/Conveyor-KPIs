/* KPI Conveyor – lógica de la página.
   Solo pide datos a /api/... (nunca manda SQL) y los dibuja. */
"use strict";

// ------------------------------------------------------------------ utilidades
const $ = (id) => document.getElementById(id);
const LOC = "es-MX";
const nf0 = new Intl.NumberFormat(LOC, { maximumFractionDigits: 0 });
const nf1 = new Intl.NumberFormat(LOC, { minimumFractionDigits: 1, maximumFractionDigits: 1 });
const mon = new Intl.NumberFormat(LOC, { style: "currency", currency: "MXN", minimumFractionDigits: 2 });
const DIAS = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];
const SEMANA = ["Lunes", "Martes", "Miércoles", "Jueves", "Viernes", "Sábado", "Domingo"];

const esNum = (v) => v !== null && v !== undefined && v !== "" && !isNaN(v);
const n0 = (v) => (esNum(v) ? nf0.format(v) : "–");
const n1 = (v) => (esNum(v) ? nf1.format(v) : "–");
const dinero = (v) => (esNum(v) ? mon.format(v) : "–");
const pct = (v) => (esNum(v) ? nf1.format(v) + " %" : "–");

function aFecha(s) {                 // "2026-09-24" -> Date local (sin corrimiento de zona)
  const [y, m, d] = s.slice(0, 10).split("-").map(Number);
  return new Date(y, m - 1, d);
}
function iso(f) {                    // Date -> "2026-09-24"
  const p = (x) => String(x).padStart(2, "0");
  return `${f.getFullYear()}-${p(f.getMonth() + 1)}-${p(f.getDate())}`;
}
function sumarDias(s, n) { const f = aFecha(s); f.setDate(f.getDate() + n); return iso(f); }
function diaCorto(s) { const f = aFecha(s); return `${DIAS[f.getDay()]} ${String(f.getDate()).padStart(2, "0")}/${String(f.getMonth() + 1).padStart(2, "0")}`; }
function hora(ts) { return ts ? ts.slice(11, 16) : "–"; }        // "2026-09-24T07:05:00" -> "07:05"
function duracion(min) {
  if (!esNum(min)) return "–";
  if (min < 60) return `${min} min`;
  const h = Math.floor(min / 60), m = min % 60;
  if (h < 48) return m ? `${h} h ${m} min` : `${h} h`;
  return `${Math.floor(h / 24)} d ${h % 24} h`;
}
function css(nombre) { return getComputedStyle(document.documentElement).getPropertyValue(nombre).trim(); }
function td(texto, clase) { const c = document.createElement("td"); c.textContent = texto ?? "–"; if (clase) c.className = clase; return c; }
function filaVacia(tbody, columnas, texto) {
  tbody.replaceChildren();
  const tr = document.createElement("tr");
  const c = td(texto, "vacio"); c.colSpan = columnas; tr.append(c); tbody.append(tr);
}
function poner(id, texto, clase) { const e = $(id); e.textContent = texto; e.className = e.className.replace(/\b(gris|mal)\b/g, "").trim() + (clase ? " " + clase : ""); }

// ------------------------------------------------------------------ perfil de la liga (?p=CLAVE)
// La clave puede venir después del # (http://IP:8080/#p=CLAVE: no viaja por la red, así ningún
// proxy ni filtro web la ve) o como ?p=CLAVE (ligas viejas). La pestaña va en el mismo # (&t=motores).
window.HASH_INICIAL = location.hash;           // la vista simple de Tendencias lee de aquí el motor y la pestaña de la liga
const HASH = (() => { const h = location.hash.slice(1); return h.includes("=") ? new URLSearchParams(h) : null; })();
const CLAVE_EN_HASH = HASH?.get("p") || "";
const CLAVE_PERFIL = CLAVE_EN_HASH || new URLSearchParams(location.search).get("p") || "";
function hashDePestana(nombre, esPrimera) {      // el # de la dirección, conservando la clave
  if (CLAVE_EN_HASH) return "#p=" + CLAVE_EN_HASH + (esPrimera ? "" : "&t=" + nombre);
  return esPrimera ? "" : "#" + nombre;
}
function pestanaDelHash() {                     // se lee cada vez: cambia al entrar y salir del menú
  const h = location.hash.slice(1);
  if (h.includes("=")) return new URLSearchParams(h).get("t") || "";
  return h;
}
// Sin pestaña en la dirección = se abre el menú de máquinas (se decide ya, para que no parpadee).
if (!(pestanaDelHash() || new URLSearchParams(location.search).get("tab"))) document.body.classList.add("en-menu");
{
  const fetchOriginal = window.fetch.bind(window);
  window.fetch = (url, op = {}) => {
    if (CLAVE_PERFIL && String(url).startsWith("/api"))
      op = { ...op, headers: { ...(op.headers || {}), "X-Perfil": CLAVE_PERFIL } };
    return fetchOriginal(url, op);
  };
}

// ------------------------------------------------------------------ conexión / avisos
async function pedir(url) {
  let r;
  try {
    r = await fetch(url, { cache: "no-store" });
  } catch {
    throw new Error("No hay conexión con la página (¿está encendida la compu que la publica?).");
  }
  let datos = null;
  try { datos = await r.json(); } catch { /* sin cuerpo */ }
  if (!r.ok) throw new Error(datos?.error || `Error ${r.status}`);
  return datos;
}
const errores = new Map();
function marcar(origen, error) {
  if (error) errores.set(origen, error.message); else errores.delete(origen);
  const est = $("estado"), aviso = $("aviso");
  if (errores.size) {
    est.className = "estado mal";
    $("estado-texto").textContent = "Sin datos";
    aviso.hidden = false;
    aviso.innerHTML = "";
    const b = document.createElement("strong"); b.textContent = "No se pudieron leer los datos.";
    aviso.append(b, document.createTextNode([...new Set(errores.values())].join(" · ")));
  } else {
    est.className = "estado ok";
    $("estado-texto").textContent = "Actualizado " + new Date().toLocaleTimeString(LOC, { hour: "2-digit", minute: "2-digit", second: "2-digit" });
    aviso.hidden = true;
  }
}

// ------------------------------------------------------------------ gráficas (Chart.js)
const graficas = {};
const ultimos = {};    // últimos datos de cada gráfica, para redibujar al cambiar claro/oscuro

function grafica(id, colorVar, etiquetas, valores, formatoY, textoTooltip) {
  ultimos[id] = [colorVar, etiquetas, valores, formatoY, textoTooltip];
  const g = graficas[id];
  if (g) {
    g.data.labels = etiquetas;
    g.data.datasets[0].data = valores;
    Object.assign(g._h, { tt: textoTooltip, fy: formatoY });   // el recuadro del mouse usa los datos NUEVOS
    g.update();
    return;
  }
  const texto2 = css("--texto-2"), rejilla = css("--rejilla"), superficie = css("--superficie"), texto = css("--texto");
  const h = { tt: textoTooltip, fy: formatoY };   // se reemplaza en cada actualización
  graficas[id] = new Chart($(id), {
    type: "bar",
    data: {
      labels: etiquetas,
      datasets: [{
        data: valores,
        backgroundColor: css(colorVar),
        hoverBackgroundColor: css(colorVar),
        borderRadius: 4,
        borderSkipped: "start",
        maxBarThickness: 24,
        categoryPercentage: 0.8,
        barPercentage: 0.9,
      }],
    },
    options: {
      responsive: true,
      maintainAspectRatio: false,
      animation: { duration: 250 },
      interaction: { mode: "index", intersect: false },
      plugins: {
        legend: { display: false },
        tooltip: {
          backgroundColor: superficie, titleColor: texto, bodyColor: texto2,
          borderColor: rejilla, borderWidth: 1, padding: 10, displayColors: false,
          callbacks: { label: (c) => h.tt(c.dataIndex) },
        },
      },
      scales: {
        x: { grid: { display: false }, border: { color: rejilla }, ticks: { color: texto2 } },
        y: {
          beginAtZero: true,
          grid: { color: rejilla }, border: { display: false },
          ticks: { color: texto2, maxTicksLimit: 6, callback: (v) => h.fy(v) },
        },
      },
    },
  });
  graficas[id]._h = h;
}
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => {
  for (const id of Object.keys(graficas)) { graficas[id].destroy(); delete graficas[id]; }
  for (const [id, args] of Object.entries(ultimos)) grafica(id, ...args);
  for (const [id, args] of Object.entries(ultimosMulti)) graficaMulti(id, ...args);
});

// Gráfica con varias series (comparativo): barras agrupadas o líneas, con leyenda.
const ultimosMulti = {};
function graficaMulti(id, tipo, etiquetas, series, formato, titulo, opciones = {}) {
  ultimosMulti[id] = [tipo, etiquetas, series, formato, titulo, opciones];
  const apilado = !!opciones.apilado;
  const h = { formato, titulo, opciones };
  const g = graficas[id];
  if (g) {
    g.data.labels = etiquetas;
    series.forEach((s, i) => { g.data.datasets[i].data = s.datos; g.data.datasets[i].label = s.nombre; });
    Object.assign(g._h, { formato, titulo, opciones });   // datos NUEVOS para el recuadro del mouse
    g.update();
    return;
  }
  const texto2 = css("--texto-2"), rejilla = css("--rejilla"), superficie = css("--superficie"), texto = css("--texto");
  graficas[id] = new Chart($(id), {
    type: tipo,
    data: {
      labels: etiquetas,
      datasets: series.map((s, si) => tipo === "line"
        ? { label: s.nombre, data: s.datos, borderColor: css(s.color), backgroundColor: css(s.color),
            borderWidth: 2, pointRadius: 4, pointHoverRadius: 6, pointBorderColor: superficie, pointBorderWidth: 2,
            tension: 0, spanGaps: false }
        : apilado
        ? { label: s.nombre, data: s.datos, backgroundColor: css(s.color), hoverBackgroundColor: css(s.color),
            // 2 px de separación entre segmentos; solo el de arriba lleva la punta redondeada
            borderRadius: si === series.length - 1 ? { topLeft: 4, topRight: 4 } : 0, borderSkipped: "start",
            maxBarThickness: 24, categoryPercentage: 0.8, barPercentage: 0.9,
            borderColor: superficie, borderWidth: si === 0 ? 0 : { bottom: 2 } }
        : { label: s.nombre, data: s.datos, backgroundColor: css(s.color), hoverBackgroundColor: css(s.color),
            borderRadius: 4, borderSkipped: "start", maxBarThickness: 24, categoryPercentage: 0.8, barPercentage: 0.9,
            borderColor: superficie, borderWidth: { left: 1, right: 1 } }),
    },
    options: {
      responsive: true,
      maintainAspectRatio: false,
      animation: { duration: 250 },
      interaction: { mode: "index", intersect: false },
      plugins: {
        legend: {
          display: true, position: "top", align: "end",
          labels: { color: texto2, boxWidth: 12, boxHeight: 12, useBorderRadius: true, borderRadius: 2 },
        },
        tooltip: {
          backgroundColor: superficie, titleColor: texto, bodyColor: texto2,
          borderColor: rejilla, borderWidth: 1, padding: 10, boxPadding: 4,
          callbacks: {
            title: (items) => (h.titulo ? h.titulo(items[0].dataIndex) : items[0].label),
            label: (c) => ` ${c.dataset.label}: ${c.raw === null || c.raw === undefined ? "sin dato" : (h.opciones.ft || h.formato)(c.raw)}`,
            footer: (items) => (h.opciones.pie ? h.opciones.pie(items[0].dataIndex) : ""),
          },
        },
      },
      scales: {
        x: { stacked: apilado, grid: { display: false }, border: { color: rejilla }, ticks: { color: texto2 } },
        y: {
          stacked: apilado, beginAtZero: true, grid: { color: rejilla }, border: { display: false },
          max: opciones.max, suggestedMax: opciones.sugMax,
          ticks: { color: texto2, maxTicksLimit: opciones.paso ? undefined : 6, stepSize: opciones.paso, precision: opciones.enteros ? 0 : undefined,
                   callback: (v) => h.formato(v) },
        },
      },
    },
  });
  graficas[id]._h = h;
}

function tablaDatos(id, encabezados, filas) {
  const t = $(id);
  t.replaceChildren();
  const th = document.createElement("thead"), tr = document.createElement("tr");
  encabezados.forEach((h, i) => { const c = document.createElement("th"); c.textContent = h; if (i) c.className = "num"; tr.append(c); });
  th.append(tr);
  const tb = document.createElement("tbody");
  if (!filas.length) filaVacia(tb, encabezados.length, "Sin datos en el periodo");
  for (const f of filas) {
    const r = document.createElement("tr");
    f.forEach((v, i) => r.append(td(v, i ? "num" : "")));
    tb.append(r);
  }
  t.append(th, tb);
}

// ------------------------------------------------------------------ EN VIVO
async function cargarVivo() {
  try {
    const v = await pedir("/api/vivo");
    RESUMEN.activos = v.activos; if (enMenu()) pintarMenu();
    $("vivo-nota").textContent = `Día de producción ${diaCorto(v.dia_produccion)} desde las 7:00 am · se actualiza cada 30 s`;
    poner("v-activos", n0(v.activos));
    poner("v-abiertos", n0(v.abiertos));
    $("v-abiertos-sub").textContent = v.abiertos_viejos
      ? `de menos de ${v.horas_max} h · ${n0(v.abiertos_viejos)} con más de ${v.horas_max} h no se muestran`
      : `cargados hace menos de ${v.horas_max} h`;
    $("cargados-nota").textContent = `Carritos con carga que todavía no se descargan (de menos de ${v.horas_max} h)`;
    poner("v-cargas", n0(v.cargas_dia));
    poner("v-vacios", n0(v.vacios_dia));
    $("v-vacios-sub").dataset.base = v.cargas_dia ? `${nf1.format(100 * v.vacios_dia / v.cargas_dia)} % de las cargas · job PASS` : "job PASS";
    notaVaciosVivo();
    poner("v-sinjob", n0(v.sin_job_dia), v.sin_job_dia ? "mal" : "");
    $("v-sinjob-sub").textContent = v.cargas_dia ? `${nf1.format(100 * (v.sin_job_dia || 0) / v.cargas_dia)} % de las cargas · job vacío o NULL` : "job vacío o NULL";
    poner("v-piezas", n0(v.piezas_dia));
    $("v-piezas-sub").textContent = `en ${n0(v.descargas_dia)} carritos descargados`;
    if (esNum(v.minutos_sin_cambios)) {
      poner("v-cambio", v.minutos_sin_cambios < 1 ? "ahora" : duracion(v.minutos_sin_cambios));
      $("v-cambio-sub").textContent = v.minutos_sin_cambios < 1 ? "un carrito cambió hace menos de 1 min" : "sin cambios en los carritos";
    } else {
      poner("v-cambio", "sin datos", "gris");
    }

    const tb = $("cargados-tabla").querySelector("tbody");
    if (!v.cargados.length) filaVacia(tb, 6, "No hay carritos cargados en este momento");
    else {
      tb.replaceChildren();
      for (const c of v.cargados) {
        const tr = document.createElement("tr");
        tr.append(td(c.carrier, "num"), td(c.job ?? "(sin job)"), td(c.item, "largo"), td(n0(c.qty), "num"),
                  td(c.cargado, "num"), td(duracion(c.minutos), "num"));
        tr.lastChild.title = `${c.minutos} minutos`;
        tb.append(tr);
      }
    }
    marcar("vivo");
  } catch (e) { marcar("vivo", e); }
}

// ------------------------------------------------------------------ DJs DEL DÍA
let djsDia = null, djsHoy = null;
async function cargarDjs() {
  try {
    const d = await pedir("/api/djs" + (djsDia ? "?dia=" + djsDia : ""));
    djsHoy = d.hoy;
    djsDia = d.actual ? null : d.dia;           // null = seguir al día de producción actual
    if (d.actual) { RESUMEN.djsDia = d.filas.length; if (enMenu()) pintarMenu(); }
    $("djs-dia").value = d.dia;
    $("djs-dia").max = d.hoy;
    $("djs-sig").disabled = d.dia >= d.hoy;
    $("djs-hoy").disabled = d.actual;
    const sig = diaCorto(sumarDias(d.dia, 1));
    $("djs-nota").textContent = `${diaCorto(d.dia)} 7:00 am → ${sig} 7:00 am` + (d.actual ? " · día en curso" : "");

    const tb = $("djs-tabla").querySelector("tbody"), tf = $("djs-tabla").querySelector("tfoot");
    tf.replaceChildren();
    if (!d.filas.length) { filaVacia(tb, 7, "No hay DJs cargados en este día de producción"); return marcar("djs"); }
    tb.replaceChildren();
    let car = 0, pz = 0, comp = 0;
    for (const f of d.filas) {
      car += f.carritos; pz += f.piezas; comp += f.completos;
      const tr = document.createElement("tr");
      const conDia = (ts) => (ts && ts.slice(0, 10) !== d.dia ? `${hora(ts)} (${ts.slice(8, 10)}/${ts.slice(5, 7)})` : hora(ts));
      tr.append(td(f.job), td(f.item, "largo"), td(n0(f.carritos), "num"), td(n0(f.piezas), "num"),
                td(`${n0(f.completos)} de ${n0(f.carritos)}`, "num"), td(conDia(f.primera_carga), "num"), td(conDia(f.ultima_carga), "num"));
      if (f.item) tr.children[1].title = f.item;
      tb.append(tr);
    }
    const tot = document.createElement("tr");
    tot.append(td(`${d.filas.length} DJ${d.filas.length === 1 ? "" : "s"}`), td(""), td(n0(car), "num"), td(n0(pz), "num"),
               td(`${n0(comp)} de ${n0(car)}`, "num"), td(""), td(""));
    tf.append(tot);
    marcar("djs");
  } catch (e) { marcar("djs", e); }
  finally { window.alCargarDjs?.($("djs-dia").value); }   // planos.js: DJs sin plano del mismo día
}
$("djs-ant").onclick = () => { djsDia = sumarDias($("djs-dia").value, -1); cargarDjs(); };
$("djs-sig").onclick = () => { const s = sumarDias($("djs-dia").value, 1); djsDia = s >= djsHoy ? null : s; cargarDjs(); };
$("djs-hoy").onclick = () => { djsDia = null; cargarDjs(); };
$("djs-dia").onchange = (e) => { if (e.target.value) { djsDia = e.target.value >= djsHoy ? null : e.target.value; cargarDjs(); } };

// ------------------------------------------------------------------ PERIODO
const filtro = { desde: null, hasta: null, costo: 450, excluir: new Set() };

function leerUrl(costoDefecto) {
  const q = new URLSearchParams(location.search);
  const hoy = iso(new Date());
  const valida = (s) => /^\d{4}-\d{2}-\d{2}$/.test(s || "");
  filtro.desde = valida(q.get("desde")) ? q.get("desde") : hoy.slice(0, 8) + "01";
  filtro.hasta = valida(q.get("hasta")) ? q.get("hasta") : hoy;
  filtro.costo = esNum(q.get("costo")) ? Number(q.get("costo")) : costoDefecto;
  filtro.excluir = new Set((q.get("excluir") || "").split(",").filter(valida));
}
function escribirUrl() {
  const q = new URLSearchParams({ desde: filtro.desde, hasta: filtro.hasta });
  if (CLAVE_PERFIL && !CLAVE_EN_HASH) { q.delete("p"); q.set("p", CLAVE_PERFIL); }    // se conserva la liga (?p=)
  if (Number(filtro.costo) !== Number(config.costoHora)) q.set("costo", filtro.costo);   // solo si no es el fijo
  if (filtro.excluir.size) q.set("excluir", [...filtro.excluir].sort().join(","));
  history.replaceState(null, "", "?" + q.toString() + location.hash);   // la dirección se puede compartir
}
function pintarFiltros() {
  $("f-desde").value = filtro.desde; $("f-hasta").value = filtro.hasta; $("f-costo").value = filtro.costo;
  notaCosto();
  const n = filtro.excluir.size;
  $("chip-ignorados").hidden = !n;
  $("chip-texto").textContent = `${n} día${n === 1 ? "" : "s"} ignorado${n === 1 ? "" : "s"}`;
}

async function cargarKpis() {
  escribirUrl(); pintarFiltros();
  const q = new URLSearchParams({ desde: filtro.desde, hasta: filtro.hasta, costo: filtro.costo, excluir: [...filtro.excluir].join(",") });
  try {
    const k = await pedir("/api/kpis?" + q.toString());
    tarjetasPeriodo(k);
    graficasPeriodo(k);
    tablaDias(k.detalle_dias);
    marcar("kpis");
  } catch (e) { marcar("kpis", e); }
  cargarLargos();
}

// ------------------------------------------------------------------ CICLOS LARGOS (script 11)
const textoUmbral = (m) => (m % 60 === 0 ? `${m / 60} h` : `${m} min`);
async function cargarLargos() {
  const u = Number($("largos-umbral").value) || config.umbralLargo || 120;
  const q = new URLSearchParams({ desde: filtro.desde, hasta: filtro.hasta, excluir: [...filtro.excluir].join(","), umbral: u });
  $("largos-titulo").textContent = `Ciclos de carga a descarga de más de ${textoUmbral(u)}`;
  $("l-total-label").textContent = `Ciclos de más de ${textoUmbral(u)}`;
  try {
    // fallas durante los ciclos largos (telemetría): si no hay permiso, lo demás sale igual
    const [L, F] = await Promise.all([pedir("/api/largos?" + q.toString()),
                                      pedir("/api/largos/fallas?" + q.toString()).catch((e) => ({ error: e.message }))]);
    const r = L.rango || {};
    if (F.error) {
      poner("l-falla", "–", "gris"); $("l-falla-sub").textContent = "sin telemetría"; $("l-falla-sub").title = F.error;
    } else {
      poner("l-falla", n0(F.con_falla));
      $("l-falla-sub").title = "";
      $("l-falla-sub").textContent = F.largos
        ? `${nf1.format(100 * F.con_falla / F.largos)} % de los largos · ${n1(F.min_falla_prom)} min de falla en promedio` +
          (F.telemetria_desde && F.telemetria_desde > filtro.desde ? ` · telemetría desde ${diaCorto(F.telemetria_desde)}` : "")
        : "sin ciclos largos";
    }
    poner("l-total", n0(r.largos));
    const limites = [L.minimo_min ? `menos de ${textoUmbral(L.minimo_min)}` : "", L.maximo_h > 0 ? `más de ${L.maximo_h} h` : ""]
      .filter(Boolean).join(" ni los de ");
    $("l-total-sub").textContent = `de ${n0(r.eventos)} ciclos completos` +
      (limites && r.descartados ? ` · ${n0(r.descartados)} fuera de rango no se cuentan` : "");
    $("largos-nota").textContent = "Eventos completos del periodo, según el día de descarga · se respetan los días ignorados" +
      (limites ? ` · no se cuentan los de ${limites}` : "");
    poner("l-pct", pct(r.porcentaje), esNum(r.porcentaje) ? "" : "gris");
    $("l-pct-sub").textContent = `${n0(r.largos)} de ${n0(r.eventos)}`;
    poner("l-prom", esNum(r.minutos_prom_largos) ? duracion(Math.round(r.minutos_prom_largos)) : "–", esNum(r.minutos_prom_largos) ? "" : "gris");
    $("l-prom-sub").textContent = esNum(r.minutos_max) ? `el más largo: ${duracion(Math.round(r.minutos_max))}` : "sin ciclos largos";
    // largos_vacios (base) = PASS + sin job; sin_job_por_dia separa los sin job.
    const sj = L.sin_job_por_dia || {};
    const sinJob = (d) => Math.min(sj[d.dia] || 0, d.largos_vacios);
    const dias = L.por_dia;
    const totSj = dias.reduce((t, d) => t + sinJob(d), 0);
    const totPass = Math.max(0, (r.largos_vacios || 0) - totSj);
    poner("l-vacios", n0(totPass));
    $("l-vacios-sub").textContent = r.largos
      ? `${nf1.format(100 * totPass / r.largos)} % de los largos · job PASS · + ${n0(totSj)} sin job` : "job PASS";
    graficaMulti("g-largos", "bar", dias.map((d) => diaCorto(d.dia)),
      [{ nombre: "Con DJ", color: "--serie-1", datos: dias.map((d) => d.largos - d.largos_vacios) },
       { nombre: "Vacíos (PASS)", color: "--serie-2", datos: dias.map((d) => d.largos_vacios - sinJob(d)) },
       { nombre: "Sin job", color: "--serie-3", datos: dias.map((d) => sinJob(d)) }],
      (v) => nf0.format(v), null,
      { apilado: true, enteros: true,
        pie: (i) => `Total: ${n0(dias[i].largos)} de ${n0(dias[i].eventos)} ciclos (${pct(dias[i].porcentaje_largos)})` });
    tablaDatos("t-largos", ["Día", "Ciclos", `Más de ${textoUmbral(u)}`, "%", "Vacíos (PASS)", "Sin job", "Min. prom. largos", "Min. máx.", "Descartados"],
      dias.map((d) => [diaCorto(d.dia), n0(d.eventos), n0(d.largos), pct(d.porcentaje_largos), n0(d.largos_vacios - sinJob(d)), n0(sinJob(d)),
                       n1(d.minutos_prom_largos), n1(d.minutos_max), n0(d.descartados)]));

    const tb = $("largos-tabla").querySelector("tbody");
    $("largos-det-nota").textContent = L.detalle.length >= 200 ? "Los 200 más largos del periodo" : "Del más largo al más corto";
    if (!L.detalle.length) filaVacia(tb, 7, `No hubo ciclos de más de ${textoUmbral(u)} en el periodo`);
    else {
      tb.replaceChildren();
      const fh = (ts) => `${ts.slice(8, 10)}/${ts.slice(5, 7)} ${ts.slice(11, 16)}`;
      for (const x of L.detalle) {
        const tr = document.createElement("tr");
        tr.append(td(x.carrito, "num"), td(x.job ?? "(sin job)"), td(x.item, "largo"), td(fh(x.carga), "num"),
                  td(fh(x.descarga), "num"), td(duracion(Math.round(x.minutos)), "num"));
        const mf = F.error || (F.telemetria_desde && x.dia < F.telemetria_desde) ? null : F.por_id?.[x.id_carga];
        tr.append(td(esNum(mf) ? duracion(Math.round(mf)) : "–", "num"));
        tb.append(tr);
      }
    }
    marcar("largos");
  } catch (e) { marcar("largos", e); }
}
$("largos-umbral").onchange = () => cargarLargos();

function tarjetasPeriodo(k) {
  const c = k.costo_rango || {}, v = k.vacios_rango || {}, d = k.dwell || {}, p = k.primera_carga || {};
  poner("k-costo", dinero(c.costo_por_pieza), esNum(c.costo_por_pieza) ? "" : "gris");
  $("k-costo-sub").textContent = `Costo total ${dinero(c.costo_total)} · ${n0(c.horas_con_produccion)} h con producción`;
  poner("k-pzh", n1(c.piezas_por_hora), esNum(c.piezas_por_hora) ? "" : "gris");
  $("k-pzh-sub").textContent = `${n0(c.piezas)} piezas en ${n0(c.cargas)} carritos` +
    (c.descartados ? ` · ${n0(c.descartados)} fuera del filtro` : "");
  poner("k-vacios", pct(v.porcentaje_vacios), esNum(v.porcentaje_vacios) ? "" : "gris");
  $("k-vacios-sub").textContent = `${n0(v.vacios_total)} de ${n0(v.carritos_total)} carritos · ${n1(v.vacios_promedio_dia)} por día`;
  poner("k-sinjob", pct(v.porcentaje_sin_job), esNum(v.porcentaje_sin_job) ? "" : "gris");
  $("k-sinjob-sub").textContent = `${n0(v.sin_job_total)} de ${n0(v.carritos_total)} carritos · ${n1(v.sin_job_promedio_dia)} por día · no cuentan como PASS`;
  poner("k-dwell", esNum(d.dwell_min) ? n1(d.dwell_min) + " min" : "–", esNum(d.dwell_min) ? "" : "gris");
  $("k-dwell-sub").textContent = (esNum(d.dwell_min) ? `mín ${n1(d.dwell_mas_corto)} · máx ${n1(d.dwell_mas_largo)} · ${n0(d.cargas)} carritos` : "sin descargas con dwell") +
    (d.descartados ? ` · ${n0(d.descartados)} fuera del filtro` : "");
  poner("k-primera", p.hora_promedio || "–", p.hora_promedio ? "" : "gris");
  $("k-primera-sub").textContent = p.hora_promedio ? `más temprana ${p.mas_temprana} · más tardía ${p.mas_tardia} · ${n0(p.dias)} días` : "sin cargas en el periodo";
}

function porHora(filas) {           // rellena las horas intermedias sin dato
  if (!filas.length) return [];
  const min = Math.min(...filas.map((f) => f.hora_del_dia)), max = Math.max(...filas.map((f) => f.hora_del_dia));
  const m = new Map(filas.map((f) => [f.hora_del_dia, f]));
  const r = [];
  for (let h = min; h <= max; h++) r.push(m.get(h) || { hora_del_dia: h });
  return r;
}
const hh = (h) => String(h).padStart(2, "0") + ":00";

function graficasPeriodo(k) {
  const ch = porHora(k.costo_por_hora);
  grafica("g-costo", "--serie-1", ch.map((f) => hh(f.hora_del_dia)), ch.map((f) => f.costo_por_pieza ?? null),
    (v) => mon.format(v),
    (i) => {
      const f = ch[i];
      return esNum(f.costo_por_pieza)
        ? [`Costo por pieza: ${dinero(f.costo_por_pieza)}`, `Piezas por hora: ${n1(f.piezas_promedio)}`, `Días con producción: ${n0(f.dias)}`]
        : "Sin producción";
    });
  tablaDatos("t-costo", ["Hora", "Costo por pieza", "Piezas por hora", "Piezas", "Carritos", "Días"],
    k.costo_por_hora.map((f) => [hh(f.hora_del_dia), dinero(f.costo_por_pieza), n1(f.piezas_promedio), n0(f.piezas), n0(f.carritos), n0(f.dias)]));

  // Vacíos (PASS) y sin job, apilados: la altura total = carritos sin piezas por día.
  const vh = porHora(k.vacios_por_hora);
  graficaMulti("g-vhora", "bar", vh.map((f) => hh(f.hora_del_dia)),
    [{ nombre: "Vacíos (PASS)", color: "--serie-2", datos: vh.map((f) => f.vacios_promedio ?? null) },
     { nombre: "Sin job", color: "--serie-3", datos: vh.map((f) => f.sin_job_promedio ?? null) }],
    (v) => nf1.format(v), null,
    { apilado: true, pie: (i) => (esNum(vh[i].dias) ? `Por día · ${n0(vh[i].dias)} días con cargas en esa hora` : "Sin cargas") });
  tablaDatos("t-vhora", ["Hora", "Vacíos por día", "Vacíos total", "Sin job por día", "Sin job total", "Días"],
    k.vacios_por_hora.map((f) => [hh(f.hora_del_dia), n1(f.vacios_promedio), n0(f.vacios_total), n1(f.sin_job_promedio), n0(f.sin_job_total), n0(f.dias)]));

  const vs = k.vacios_semana;
  graficaMulti("g-vsem", "bar", vs.map((f) => SEMANA[f.num_dia]),
    [{ nombre: "Vacíos (PASS)", color: "--serie-2", datos: vs.map((f) => f.vacios_promedio) },
     { nombre: "Sin job", color: "--serie-3", datos: vs.map((f) => f.sin_job_promedio) }],
    (v) => nf1.format(v), null,
    { apilado: true, pie: (i) => `Por día · ${n0(vs[i].dias_medidos)} días medidos` });
  tablaDatos("t-vsem", ["Día", "Vacíos por día", "Vacíos total", "Sin job por día", "Sin job total", "Días medidos"],
    vs.map((f) => [SEMANA[f.num_dia], n1(f.vacios_promedio), n0(f.vacios_total), n1(f.sin_job_promedio), n0(f.sin_job_total), n0(f.dias_medidos)]));
}

function tablaDias(filas) {
  const tb = $("dias-tabla").querySelector("tbody");
  if (!filas.length) return filaVacia(tb, 6, "Sin actividad en el periodo");
  tb.replaceChildren();
  for (const f of filas) {
    const tr = document.createElement("tr");
    const ign = filtro.excluir.has(f.dia);
    if (ign) tr.className = "ignorado";
    const c = document.createElement("td"), chk = document.createElement("input");
    chk.type = "checkbox"; chk.checked = ign; chk.setAttribute("aria-label", "Ignorar " + diaCorto(f.dia));
    chk.onchange = () => { chk.checked ? filtro.excluir.add(f.dia) : filtro.excluir.delete(f.dia); cargarKpis(); };
    c.append(chk);
    tr.append(c, td(diaCorto(f.dia) + " " + f.dia.slice(0, 4)), td(n0(f.piezas), "num"), td(n0(f.cargas), "num"), td(n0(f.vacios), "num"), td(n0(f.sin_job), "num"));
    tb.append(tr);
  }
}

$("filtros").onsubmit = (e) => {
  e.preventDefault();
  filtro.desde = $("f-desde").value; filtro.hasta = $("f-hasta").value; filtro.costo = Number($("f-costo").value);
  if (filtro.hasta < filtro.desde) [filtro.desde, filtro.hasta] = [filtro.hasta, filtro.desde];
  cargarKpis();
};
document.querySelectorAll("[data-atajo]").forEach((b) => (b.onclick = () => {
  const hoy = new Date(), a = b.dataset.atajo;
  if (a === "7") { filtro.hasta = iso(hoy); filtro.desde = sumarDias(filtro.hasta, -6); }
  if (a === "mes") { filtro.hasta = iso(hoy); filtro.desde = filtro.hasta.slice(0, 8) + "01"; }
  if (a === "mesant") {
    const ini = new Date(hoy.getFullYear(), hoy.getMonth() - 1, 1), fin = new Date(hoy.getFullYear(), hoy.getMonth(), 0);
    filtro.desde = iso(ini); filtro.hasta = iso(fin);
  }
  filtro.costo = Number($("f-costo").value) || filtro.costo;
  cargarKpis();
}));
$("chip-quitar").onclick = () => { filtro.excluir.clear(); cargarKpis(); };

// ------------------------------------------------------------------ COSTO FIJO
let config = { costoHora: 450, costoCambiadoEl: null, requiereClave: false, equipo: "" };

function notaCosto() {
  const actual = Number($("f-costo").value);
  $("fijar-abrir").hidden = config.puedeFijar !== true;       // solo en la compu de la página
  $("fd-abrir").hidden = config.puedeFijar !== true;
  notaFiltros();
  let t = `Costo fijo guardado: ${dinero(config.costoHora)}` + (config.costoCambiadoEl ? ` (desde ${config.costoCambiadoEl})` : "");
  if (config.puedeFijar === false) t += " · se cambia desde la compu donde está instalada la página";
  if ($("f-costo").value !== "" && actual !== Number(config.costoHora)) t += ` · estás viendo el periodo con ${dinero(actual)}, sin guardar`;
  $("costo-nota").textContent = t;
}
$("f-costo").addEventListener("input", notaCosto);

$("fijar-abrir").onclick = () => {
  const c = Number($("f-costo").value);
  if (!($("f-costo").value !== "" && c >= 0)) { $("f-costo").focus(); return; }
  $("fijar-texto").textContent = `¿Guardar ${dinero(c)} como costo por hora para todos los que abren la página?`;
  $("fijar-clave-caja").hidden = !config.requiereClave;
  $("fijar-clave").value = "";
  $("fijar-msg").textContent = ""; $("fijar-msg").className = "nota";
  $("fijar").hidden = false;
  (config.requiereClave ? $("fijar-clave") : $("fijar-guardar")).focus();
};
$("fijar-cancelar").onclick = () => { $("fijar").hidden = true; };
$("fijar-clave").addEventListener("keydown", (e) => { if (e.key === "Enter") $("fijar-guardar").click(); });
$("fijar-guardar").onclick = async () => {
  const b = $("fijar-guardar");
  b.disabled = true;
  try {
    const r = await fetch("/api/costo", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ costo: Number($("f-costo").value), clave: $("fijar-clave").value }),
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || `Error ${r.status}`);
    config.costoHora = d.costoHora; config.costoCambiadoEl = d.costoCambiadoEl;
    $("cmp-costo").value = d.costoHora; cmp.cargado = false;
    filtro.costo = d.costoHora;
    $("fijar").hidden = true;
    cargarKpis();
  } catch (e) {
    $("fijar-msg").textContent = e.message; $("fijar-msg").className = "nota error-texto";
  } finally { b.disabled = false; }
};

// ------------------------------------------------------------------ FILTROS DE DATOS
// El botón solo aparece en la compu donde está instalada la página (el servidor además lo
// rechaza desde otras compus). La nota con los filtros activos la ven todos.
function notaFiltros() {
  const t = config.filtrosTexto || "";
  $("fd-nota").hidden = !t;
  $("fd-nota").textContent = t ? `Filtros de datos activos: ${t}` + (config.filtrosCambiadoEl ? ` (desde ${config.filtrosCambiadoEl})` : "") : "";
}
const campoFd = [["fd-dmin", "dwellMin"], ["fd-dmax", "dwellMax"], ["fd-qmin", "qtyMin"], ["fd-qmax", "qtyMax"],
                 ["fd-cmin", "cicloMinMin"], ["fd-cmax", "cicloMaxHoras"]];
$("fd-abrir").onclick = () => {
  const f = config.filtros || {};
  for (const [id, k] of campoFd) $(id).value = esNum(f[k]) ? f[k] : "";
  $("fd-hora").value = f.primeraDesde || "";
  $("fd-cmax").placeholder = String(config.maxCicloPorDefecto ?? 6);
  $("fd-cmax-nota").textContent = `(vacío = ${config.maxCicloPorDefecto ?? 6} h de appsettings; 0 = sin límite)`;
  $("fd-clave-caja").hidden = !config.requiereClave;
  $("fd-clave").value = ""; $("fd-msg").textContent = ""; $("fd-msg").className = "nota";
  $("fd").hidden = false;
};
$("fd-cancelar").onclick = () => { $("fd").hidden = true; };
async function guardarFiltros(filtros) {
  const b = $("fd-guardar"); b.disabled = true;
  try {
    const r = await fetch("/api/filtros", {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ filtros, clave: $("fd-clave").value }),
    });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || `Error ${r.status}`);
    Object.assign(config, { filtros: d.filtros, filtrosTexto: d.filtrosTexto, filtrosCambiadoEl: d.filtrosCambiadoEl });
    $("fd").hidden = true; notaFiltros();
    cmp.cargado = false;
    cargarKpis();
    if (!$("tab-comparativo").hidden) cargarComparativo();
  } catch (e) {
    $("fd-msg").textContent = e.message; $("fd-msg").className = "nota error-texto";
  } finally { b.disabled = false; }
}
$("fd-guardar").onclick = () => {
  const f = {};
  const num = (id) => ($(id).value === "" ? null : Number($(id).value));
  f.DwellMin = num("fd-dmin"); f.DwellMax = num("fd-dmax");
  f.QtyMin = num("fd-qmin"); f.QtyMax = num("fd-qmax");
  f.CicloMinMin = num("fd-cmin"); f.CicloMaxHoras = num("fd-cmax");
  f.PrimeraDesde = $("fd-hora").value || null;
  guardarFiltros(f);
};
$("fd-quitar").onclick = () => guardarFiltros({});

// ------------------------------------------------------------------ EXCEL
async function descargar(url, nombre, boton) {
  const texto = boton.textContent;
  boton.disabled = true; boton.textContent = "Preparando…";
  try {
    let r;
    try { r = await fetch(url, { cache: "no-store" }); }
    catch { throw new Error("No hay conexión con la página."); }
    if (!r.ok) { const d = await r.json().catch(() => ({})); throw new Error(d.error || `Error ${r.status}`); }
    const blob = await r.blob();
    const a = document.createElement("a");
    a.href = URL.createObjectURL(blob); a.download = nombre;
    document.body.append(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(a.href), 10_000);
    marcar("excel");
  } catch (e) { marcar("excel", e); }
  finally { boton.disabled = false; boton.textContent = texto; }
}
$("excel-periodo").onclick = (e) => {
  const q = new URLSearchParams({ desde: filtro.desde, hasta: filtro.hasta, costo: filtro.costo, excluir: [...filtro.excluir].join(","),
                                  umbral: $("largos-umbral").value });
  descargar("/api/excel?" + q.toString(), `KPI_Conveyor_${filtro.desde}_a_${filtro.hasta}.xlsx`, e.currentTarget);
};
$("djs-excel").onclick = (e) => {
  const dia = $("djs-dia").value;
  descargar("/api/excel/djs" + (djsDia ? "?dia=" + djsDia : ""), `DJs_${dia}.xlsx`, e.currentTarget);
};

// ------------------------------------------------------------------ COMPARATIVO
// Periodo actual = los últimos N días hasta "hasta" (incluido); anterior = los N días de antes.
const IND = [
  { et: "Costo por pieza",        o: "costo_rango",   c: "costo_por_pieza",      f: dinero, mejor: -1, tile: true },
  { et: "Piezas por hora",        o: "costo_rango",   c: "piezas_por_hora",      f: n1,     mejor: +1, tile: true },
  { et: "Piezas",                 o: "costo_rango",   c: "piezas",               f: n0,     mejor: +1, tile: true },
  { et: "Carritos con piezas",    o: "costo_rango",   c: "cargas",               f: n0,     mejor: +1 },
  { et: "Horas con producción",   o: "costo_rango",   c: "horas_con_produccion", f: n0,     mejor: +1 },
  { et: "Costo total",            o: "costo_rango",   c: "costo_total",          f: dinero, mejor: 0 },
  { et: "Carritos vacíos (PASS)", o: "vacios_rango",  c: "porcentaje_vacios",    f: pct,    mejor: -1, tile: true, puntos: true },
  { et: "Vacíos",                 o: "vacios_rango",  c: "vacios_total",         f: n0,     mejor: -1 },
  { et: "Vacíos por día",         o: "vacios_rango",  c: "vacios_promedio_dia",  f: n1,     mejor: -1 },
  { et: "Carritos sin job",       o: "vacios_rango",  c: "porcentaje_sin_job",   f: pct,    mejor: -1, tile: true, puntos: true },
  { et: "Sin job",                o: "vacios_rango",  c: "sin_job_total",        f: n0,     mejor: -1 },
  { et: "Sin job por día",        o: "vacios_rango",  c: "sin_job_promedio_dia", f: n1,     mejor: -1 },
  { et: "Días con actividad",     o: "vacios_rango",  c: "dias_con_actividad",   f: n0,     mejor: 0 },
  { et: "Dwell promedio",         o: "dwell",         c: "dwell_min",            f: (v) => (esNum(v) ? n1(v) + " min" : "–"), mejor: 0 },
  { et: "Primera carga del día",  o: "primera_carga", c: "minutos_promedio",     f: (v) => (esNum(v) ? hhmm(v) : "–"), mejor: 0, minutos: true },
  { et: "Ciclos de más de {u}",   o: "largos_rango",  c: "largos",               f: n0,     mejor: -1 },
  { et: "Ciclos de más de {u} (%)", o: "largos_rango", c: "porcentaje",          f: pct,    mejor: -1, puntos: true },
  // telemetría (días de producción 07:00 a 07:00)
  { et: "Disponibilidad",               o: "paros_rango", c: "disponibilidad",  f: pct, mejor: +1, tile: true, puntos: true },
  { et: "Minutos en falla",             o: "paros_rango", c: "min_falla",       f: n0,  mejor: -1, tile: true },
  { et: "Fallas",                       o: "paros_rango", c: "fallas",          f: n0,  mejor: -1 },
  { et: "MTTR falla (min)",             o: "paros_rango", c: "mttr_falla",      f: n1,  mejor: -1 },
  { et: "Minutos motor 4 (horno) parado", o: "paros_rango", c: "min_horno",     f: n0,  mejor: -1 },
  { et: "MTTR motor 4 (min)",           o: "paros_rango", c: "mttr_horno",      f: n1,  mejor: -1 },
  { et: "Vacíos con la carga inactiva", o: "paros_rango", c: "c_vacios_inactiva", f: n0, mejor: -1 },
];
const nf2 = new Intl.NumberFormat(LOC, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
function hhmm(min) { return `${String(Math.floor(min / 60)).padStart(2, "0")}:${String(min % 60).padStart(2, "0")}`; }
const fc = (s) => `${s.slice(8, 10)}/${s.slice(5, 7)}`;
const cmp = { cargado: false };

function periodosCmp() {
  const n = Number($("cmp-dias").value), actH = $("cmp-hasta").value;
  const actD = sumarDias(actH, -(n - 1)), antH = sumarDias(actD, -1), antD = sumarDias(antH, -(n - 1));
  return { n, antD, antH, actD, actH };
}
function valor(k, ind) { const o = k[ind.o]; return o && esNum(o[ind.c]) ? Number(o[ind.c]) : null; }

// Texto y clase del cambio: ▲/▼ = sube/baja; verde = mejor, rojo = peor, gris = no se califica.
function cambio(ind, a, b) {
  if (a === null || b === null) return { texto: "–", pct: "–", res: "–", clase: "neutro" };
  const d = b - a, signo = d > 0 ? "+" : d < 0 ? "−" : "";
  let texto;
  if (ind.puntos) texto = `${signo}${nf2.format(Math.abs(d))} pts`;
  else if (ind.minutos) texto = `${signo}${nf0.format(Math.abs(d))} min`;
  else if (ind.f === dinero) texto = `${signo}${mon.format(Math.abs(d))}`;
  else texto = `${signo}${(ind.f === n1 || ind.dec === 1 ? nf1 : nf0).format(Math.abs(d))}${ind.u || ""}`;
  const pctTxt = a !== 0 ? `${signo}${nf1.format(Math.abs(d / a * 100))} %` : "–";
  const flecha = d > 0 ? "▲" : d < 0 ? "▼" : "=";
  let res = "–", clase = "neutro";
  if (d === 0) { res = "= igual"; }
  else if (ind.mejor !== 0) {
    const mejor = Math.sign(d) === ind.mejor;
    res = `${flecha} ${mejor ? "mejor" : "peor"}`; clase = mejor ? "mejor" : "peor";
  } else res = `${flecha}`;
  return { texto, pct: pctTxt, res, clase };
}

async function cargarComparativo() {
  const p = periodosCmp();
  const costo = Number($("cmp-costo").value);
  if (!p.actH || !esNum(costo)) return;
  const url = (d, h) => "/api/kpis?" + new URLSearchParams({ desde: d, hasta: h, costo });
  const hoy = iso(new Date());
  $("cmp-periodos").textContent =
    `Anterior: ${diaCorto(p.antD)} → ${diaCorto(p.antH)}   ·   Actual: ${diaCorto(p.actD)} → ${diaCorto(p.actH)}` +
    (p.actH >= hoy ? "   ·   el último día está en curso: los totales de hoy todavía no están completos" : "") +
    (config.filtrosTexto ? `   ·   filtros de datos: ${config.filtrosTexto}` : "");
  $("cmp-th-ant").textContent = `Anterior (${fc(p.antD)}–${fc(p.antH)})`;
  $("cmp-th-act").textContent = `Actual (${fc(p.actD)}–${fc(p.actH)})`;
  try {
    const [a, b] = await Promise.all([pedir(url(p.antD, p.antH)), pedir(url(p.actD, p.actH))]);
    cmp.cargado = true;
    // Ciclos largos (script 11). Si falta la función, esas filas salen con "–".
    const ul = config.umbralLargo || 120;
    const urlL = (d, h) => "/api/largos?" + new URLSearchParams({ desde: d, hasta: h, umbral: ul });
    const [la, lb] = await Promise.all([pedir(urlL(p.antD, p.antH)).catch(() => null), pedir(urlL(p.actD, p.actH)).catch(() => null)]);
    a.largos_rango = la?.rango; b.largos_rango = lb?.rango;
    // Telemetría (script 14). Si no hay permiso, esas filas salen con "–".
    const urlP = (d, h) => "/api/paros?" + new URLSearchParams({ desde: d, hasta: h });
    const [ta, tb2] = await Promise.all([pedir(urlP(p.antD, p.antH)).catch(() => null), pedir(urlP(p.actD, p.actH)).catch(() => null)]);
    a.paros_rango = ta?.rango; b.paros_rango = tb2?.rango;
    if (!tb2) $("cmp-periodos").textContent += "   ·   telemetría no disponible (script 14)";

    // tarjetas
    const tiles = $("cmp-tiles"); tiles.replaceChildren();
    for (const ind of IND.filter((i) => i.tile)) {
      const va = valor(a, ind), vb = valor(b, ind), c = cambio(ind, va, vb);
      const t = document.createElement("div"); t.className = "tile";
      const l = document.createElement("span"); l.className = "t-label"; l.textContent = ind.et;
      const v = document.createElement("span"); v.className = "t-valor" + (vb === null ? " gris" : ""); v.textContent = ind.f(vb);
      const ch = document.createElement("span"); ch.className = "cambio " + c.clase; ch.textContent = `${c.res === "–" ? "" : c.res + " · "}${c.texto} (${c.pct})`;
      const an = document.createElement("span"); an.className = "t-antes"; an.textContent = `antes ${ind.f(va)}`;
      t.append(l, v, ch, an); tiles.append(t);
    }

    // tabla
    const tb = $("cmp-tabla").querySelector("tbody"); tb.replaceChildren();
    for (const ind of IND) {
      const va = valor(a, ind), vb = valor(b, ind), c = cambio(ind, va, vb);
      const tr = document.createElement("tr");
      const res = document.createElement("td"), sp = document.createElement("span");
      sp.className = "cambio " + c.clase; sp.textContent = c.res; res.append(sp);
      tr.append(td(ind.et.replace("{u}", textoUmbral(config.umbralLargo || 120))), td(ind.f(va), "num"), td(ind.f(vb), "num"), td(c.texto, "num"), td(c.pct, "num"), res);
      tb.append(tr);
    }

    // piezas por día (día 1..N de cada periodo)
    const mapa = (k) => new Map(k.detalle_dias.map((x) => [x.dia, x]));
    const ma = mapa(a), mb = mapa(b), idx = [...Array(p.n).keys()];
    const fa = idx.map((i) => sumarDias(p.antD, i)), fb = idx.map((i) => sumarDias(p.actD, i));
    const pa = fa.map((f) => ma.get(f)?.piezas ?? 0);
    const pb = fb.map((f) => (f > hoy ? null : mb.get(f)?.piezas ?? 0));
    graficaMulti("gc-dias", "line", idx.map((i) => `Día ${i + 1}`),
      [{ nombre: `Anterior (${fc(p.antD)}–${fc(p.antH)})`, color: "--serie-antes", datos: pa },
       { nombre: `Actual (${fc(p.actD)}–${fc(p.actH)})`, color: "--serie-actual", datos: pb }],
      (v) => nf0.format(v), (i) => `Día ${i + 1} · anterior ${diaCorto(fa[i])} · actual ${diaCorto(fb[i])}`);
    tablaDatos("tc-dias", ["Día", "Fecha anterior", "Piezas anterior", "Fecha actual", "Piezas actual"],
      idx.map((i) => [`${i + 1}`, diaCorto(fa[i]), n0(pa[i]), diaCorto(fb[i]), n0(pb[i])]));

    // por hora del día
    const porHora2 = (lista, campo) => new Map(lista.map((x) => [x.hora_del_dia, x[campo]]));
    const horas = (l1, l2) => {
      const hs = [...l1, ...l2].map((x) => x.hora_del_dia);
      if (!hs.length) return [];
      const r = []; for (let h = Math.min(...hs); h <= Math.max(...hs); h++) r.push(h); return r;
    };
    const hc = horas(a.costo_por_hora, b.costo_por_hora);
    const ca = porHora2(a.costo_por_hora, "costo_por_pieza"), cb = porHora2(b.costo_por_hora, "costo_por_pieza");
    graficaMulti("gc-costo", "bar", hc.map(hh),
      [{ nombre: "Anterior", color: "--serie-antes", datos: hc.map((h) => ca.get(h) ?? null) },
       { nombre: "Actual", color: "--serie-actual", datos: hc.map((h) => cb.get(h) ?? null) }],
      (v) => mon.format(v));
    tablaDatos("tc-costo", ["Hora", "Anterior", "Actual"], hc.map((h) => [hh(h), dinero(ca.get(h)), dinero(cb.get(h))]));

    const hv = horas(a.vacios_por_hora, b.vacios_por_hora);
    const va2 = porHora2(a.vacios_por_hora, "vacios_promedio"), vb2 = porHora2(b.vacios_por_hora, "vacios_promedio");
    graficaMulti("gc-vacios", "bar", hv.map(hh),
      [{ nombre: "Anterior", color: "--serie-antes", datos: hv.map((h) => va2.get(h) ?? null) },
       { nombre: "Actual", color: "--serie-actual", datos: hv.map((h) => vb2.get(h) ?? null) }],
      (v) => nf1.format(v));
    tablaDatos("tc-vacios", ["Hora", "Anterior", "Actual"], hv.map((h) => [hh(h), n1(va2.get(h)), n1(vb2.get(h))]));
    const sa2 = porHora2(a.vacios_por_hora, "sin_job_promedio"), sb2 = porHora2(b.vacios_por_hora, "sin_job_promedio");
    graficaMulti("gc-sinjob", "bar", hv.map(hh),
      [{ nombre: "Anterior", color: "--serie-antes", datos: hv.map((h) => sa2.get(h) ?? null) },
       { nombre: "Actual", color: "--serie-actual", datos: hv.map((h) => sb2.get(h) ?? null) }],
      (v) => nf2.format(v));
    tablaDatos("tc-sinjob", ["Hora", "Anterior", "Actual"], hv.map((h) => [hh(h), n1(sa2.get(h)), n1(sb2.get(h))]));

    // telemetría por día de producción
    const pdia = (k) => new Map((k?.por_dia || []).map((x) => [x.dia, x]));
    const pma = pdia(ta), pmb = pdia(tb2);
    const fla = fa.map((f) => pma.get(f)?.min_falla ?? null), flb = fb.map((f) => pmb.get(f)?.min_falla ?? null);
    const dsa = fa.map((f) => pma.get(f)?.disponibilidad ?? null), dsb = fb.map((f) => pmb.get(f)?.disponibilidad ?? null);
    const et = idx.map((i) => `Día ${i + 1}`), tit = (i) => `Día ${i + 1} · anterior ${diaCorto(fa[i])} · actual ${diaCorto(fb[i])}`;
    graficaMulti("gc-falla", "bar", et,
      [{ nombre: "Anterior", color: "--serie-antes", datos: fla }, { nombre: "Actual", color: "--serie-actual", datos: flb }],
      (v) => `${nf0.format(v)} min`, tit);
    tablaDatos("tc-falla", ["Día", "Fecha anterior", "Min. anterior", "Fecha actual", "Min. actual"],
      idx.map((i) => [`${i + 1}`, diaCorto(fa[i]), n0(fla[i]), diaCorto(fb[i]), n0(flb[i])]));
    graficaMulti("gc-disp", "line", et,
      [{ nombre: "Anterior", color: "--serie-antes", datos: dsa }, { nombre: "Actual", color: "--serie-actual", datos: dsb }],
      (v) => `${nf0.format(v)} %`, tit, { max: 100, ft: (v) => pct(v) });
    tablaDatos("tc-disp", ["Día", "Fecha anterior", "Anterior", "Fecha actual", "Actual"],
      idx.map((i) => [`${i + 1}`, diaCorto(fa[i]), pct(dsa[i]), diaCorto(fb[i]), pct(dsb[i])]));

    marcar("cmp");
  } catch (e) { marcar("cmp", e); }
}
$("cmp-filtros").onsubmit = (e) => { e.preventDefault(); cargarComparativo(); };
$("cmp-dias").onchange = () => cargarComparativo();
$("cmp-hoy").onclick = () => { $("cmp-hasta").value = iso(new Date()); cargarComparativo(); };
$("cmp-ayer").onclick = () => { $("cmp-hasta").value = sumarDias(iso(new Date()), -1); cargarComparativo(); };
$("cmp-excel").onclick = (e) => {
  const p = periodosCmp();
  const q = new URLSearchParams({ hasta: p.actH, dias: p.n, costo: $("cmp-costo").value });
  descargar("/api/excel/comparativo?" + q.toString(), `Comparativo_${p.n}_dias_al_${p.actH}.xlsx`, e.currentTarget);
};

// ------------------------------------------------------------------ TELEMETRÍA (script 14)
// Estados de la línea: operando, no operando (disponible, motores parados), falla, horno parado,
// apagado (planeado), sin dato.
const CLASES = {
  no_operando:     { nombre: "No operando",        color: "--e-noop" },
  falla:           { nombre: "Falla",              color: "--e-falla" },
  horno:           { nombre: "Motor 4 (horno)",    color: "--e-horno" },
  apagado:         { nombre: "Apagado (planeado)", color: "--e-apag" },
  carga_activa:    { nombre: "Carga activa",       color: "--e-oper" },
  carga_inactiva:  { nombre: "Carga inactiva",     color: "--e-inactiva" },
  descarga_activa: { nombre: "Descarga activa",    color: "--e-oper" },
  descarga_inactiva: { nombre: "Descarga inactiva", color: "--e-inactiva" },
};
const diaProduccionHoy = () => iso(new Date(Date.now() - 7 * 3600_000));
const hace = (min) => (!esNum(min) ? "–" : min < 1 ? "hace menos de 1 min" : `hace ${duracion(min)}`);

// ---------- barra de estado y tarjeta "Estado de la línea" (cada 30 s)
// ---------- alarma con sonido cuando el colector no está OK (cada compu decide si suena)
// El navegador solo deja sonar una página después de un clic en ella: por eso hay un botón.
const alarma = { activa: false, ctx: null, silenciada: false, problema: false, titulo: document.title };
try { alarma.activa = localStorage.getItem("kpi-sonido") === "1"; } catch { /* sin almacenamiento */ }

function sonar(veces = 3) {
  try {
    alarma.ctx ??= new (window.AudioContext || window.webkitAudioContext)();
    const ctx = alarma.ctx;
    if (ctx.state === "suspended") ctx.resume();
    let t = ctx.currentTime + 0.05;
    for (let i = 0; i < veces; i++) {
      for (const [f, d] of [[880, 0.18], [660, 0.18]]) {         // dos tonos: ti-ta
        const o = ctx.createOscillator(), g = ctx.createGain();
        o.type = "square"; o.frequency.value = f;
        g.gain.setValueAtTime(0.0001, t); g.gain.exponentialRampToValueAtTime(0.25, t + 0.02);
        g.gain.exponentialRampToValueAtTime(0.0001, t + d);
        o.connect(g).connect(ctx.destination); o.start(t); o.stop(t + d + 0.02);
        t += d + 0.04;
      }
      t += 0.25;
    }
  } catch { /* el navegador no tiene audio */ }
}
function botonAlarma() {
  let b = $("tb-sonido");
  if (!b) {
    b = document.createElement("button");
    b.type = "button"; b.id = "tb-sonido"; b.className = "btn-sec"; b.style.marginLeft = "auto";
    b.onclick = () => {
      if (alarma.problema && alarma.activa && !alarma.silenciada) { alarma.silenciada = true; }   // silenciar hasta que se arregle
      else { alarma.activa = !alarma.activa; alarma.silenciada = false; if (alarma.activa) sonar(1); }   // probar el sonido
      try { localStorage.setItem("kpi-sonido", alarma.activa ? "1" : "0"); } catch { /* sin almacenamiento */ }
      botonAlarma();
    };
    $("tele-barra").append(b);
  }
  const suspendido = alarma.activa && (!alarma.ctx || alarma.ctx.state !== "running");
  b.textContent = !alarma.activa ? "Sonido de alarma: apagado"
    : alarma.problema && !alarma.silenciada ? "Silenciar alarma"
    : alarma.silenciada ? "Alarma silenciada (vuelve si falla otra vez)"
    : suspendido ? "Sonido de alarma: da clic en la página para activarlo"
    : "Sonido de alarma: encendido";
  b.title = "Suena cuando el colector no está OK. Cada compu lo prende o lo apaga por su cuenta.";
}
// Después de recargar, el navegador pide un clic antes de dejar sonar.
for (const ev of ["pointerdown", "keydown"])
  document.addEventListener(ev, () => {
    if (!alarma.activa) return;
    try { alarma.ctx ??= new (window.AudioContext || window.webkitAudioContext)(); alarma.ctx.resume().then(botonAlarma); } catch { /* sin audio */ }
  }, { once: false, passive: true });

function revisarAlarma(problema, texto) {
  alarma.problema = problema;
  if (!problema) {
    alarma.silenciada = false;                     // se arregló: la próxima falla vuelve a sonar
    document.title = alarma.titulo;
  } else {
    document.title = "(!) " + texto + " – " + alarma.titulo;
    if (alarma.activa && !alarma.silenciada) sonar();
  }
  botonAlarma();
}

async function cargarLinea() {
  const pc = $("tb-colector"), pl = $("tb-linea");
  const pill = (el, clase, texto, titulo = "") => { el.className = "pill " + clase; el.lastElementChild.textContent = texto; el.title = titulo; el.hidden = false; };
  try {
    const L = await pedir("/api/linea");
    const c = L.colector || {};
    // "caído" = el colector dejó de latir. Que no haya enviado en unos minutos es normal: manda por lotes.
    const caido = !c.estado || c.caido !== false;
    const aviso = config.avisoSinEnvio || 30, tarde = esNum(c.min_sin_envio) && c.min_sin_envio > aviso;
    pill(pc, caido ? "mal" : c.estado === "OK" ? "ok" : "mal",
         !c.estado ? "Sin colector" : caido ? `Colector sin latir hace ${duracion(Math.round((c.segundos_sin_latido || 0) / 60))}` : `Colector ${c.estado}`,
         esNum(c.segundos_sin_latido) ? `Último latido hace ${c.segundos_sin_latido} s` : "");
    revisarAlarma(caido || c.estado !== "OK", pc.lastElementChild.textContent);
    $("tb-datos").innerHTML = "";
    if (c.ultimo_envio) {
      const b = document.createElement("b"); b.textContent = hora(c.ultimo_envio);
      $("tb-datos").append("Datos de telemetría hasta ", b, ` (último lote ${hace(c.min_sin_envio)})`);
      if (tarde && !caido) { const w = document.createElement("span"); w.className = "cambio peor"; w.textContent = ` · no llegan datos nuevos en más de ${aviso} min`; $("tb-datos").append(w); }
      $("tb-datos").title = "El colector manda los datos por lotes: es normal que el último envío tenga algunos minutos.";
    }
    const ab = (L.abiertos || []).filter((a) => !a.sin_cambio);
    const de = (cl) => ab.find((a) => a.clase === cl);
    const M = L.motores;                                 // null si no se pueden leer los motores (script 15)
    const est = caido ? { t: "Sin dato", c: "gris" }
      : de("apagado") ? { t: "Apagado", c: "apag", a: de("apagado"), pl: "Apagado (planeado)", pc: "gris" }
      : de("falla")   ? { t: "Falla", c: "falla", a: de("falla"), pl: "Falla del conveyor en curso", pc: "mal" }
      // Sin apagado ni falla: operando si al menos un motor está encendido (corriente > su amp_marcha).
      : (M && M.encendidos === 0 && M.parados > 0)
        ? { t: "No operando", c: "apag", pl: "Línea no operando · todos los motores parados", pc: "gris" }
        : { t: "Operando", c: "oper", pc: "ok",
            pl: "Línea operando" + (M?.total ? ` · ${M.encendidos} de ${M.total} motores encendidos` : "") };
    const h = L.hoy || {}, m4 = de("horno");
    poner("v-linea", est.t, est.c);
    $("v-linea-sub").textContent = (est.a ? `desde ${hace(est.a.minutos)} · ` : caido ? "el colector no late · " : "") +
      (!caido && !est.a && M?.total ? `${M.encendidos} de ${M.total} motores encendidos` + (M.sinDato ? ` (${M.sinDato} sin dato)` : "") + " · " : "") +
      `hoy: ${n0(h.min_falla)} min en falla` + (m4 ? ` · motor 4 parado ${hace(m4.minutos)}` : h.min_horno ? ` · motor 4: ${n0(h.min_horno)} min` : "");
    if (est.pl) pill(pl, est.pc, est.pl + (est.a ? ` · desde ${hace(est.a.minutos)}` : ""));
    else pl.hidden = true;
    RESUMEN.linea = { pc: est.pc || "gris", texto: est.pl ? (est.a ? `${est.t} · desde ${hace(est.a.minutos)}` : est.t) : (caido ? "Sin dato del colector" : est.t),
                      falla: h.min_falla, horno: h.min_horno, motores: caido ? null : M };
    if (enMenu()) pintarMenu();
    else if (pestana === "mantenimiento" && !document.body.classList.contains("en-hornos")) pintarMantenimiento();
    const p4 = $("tb-motor4");
    if (m4 && !caido) pill(p4, "mal", `Motor 4 (horno) parado · desde ${hace(m4.minutos)}`);
    else p4.hidden = true;
    $("v-vacios-sub").dataset.inactiva = h.vacios_inactiva ?? "";
    notaVaciosVivo();
  } catch (e) {
    pill(pc, "gris", "Telemetría no disponible", e.message);
    RESUMEN.linea = { pc: "gris", texto: "Telemetría no disponible" }; if (enMenu()) pintarMenu();
    botonAlarma();
    $("tb-datos").textContent = e.message.length > 90 ? e.message.slice(0, 90) + "…" : e.message;
    pl.hidden = true; $("tb-motor4").hidden = true;
    poner("v-linea", "–", "gris"); $("v-linea-sub").textContent = "sin telemetría";
  }
}
function notaVaciosVivo() {   // "N con la carga inactiva" en la tarjeta de vacíos del día
  const s = $("v-vacios-sub"), n = s.dataset.inactiva;
  const base = s.dataset.base ?? "job PASS";
  s.textContent = base + (n !== undefined && n !== "" ? ` · ${n0(Number(n))} con la carga inactiva` : "");
}

// ---------- periodo de Paros y Estaciones (compartido por las dos pestañas)
const tele = { desde: null, hasta: null, comparar: true, act: null, ant: null, error: null, clave: "", dia: null };

function iniciarTele() {
  tele.hasta = diaProduccionHoy(); tele.desde = sumarDias(tele.hasta, -14);
  for (const f of document.querySelectorAll(".tele-filtros")) {
    if (!f.querySelector('[data-tatajo="hoy"]')) {          // botón "Hoy" = solo el día de producción actual
      const b = document.createElement("button");
      b.type = "button"; b.className = "btn-sec"; b.dataset.tatajo = "hoy"; b.textContent = "Hoy";
      b.title = "Solo el día de producción actual (desde las 07:00), comparado con ayer";
      f.querySelector('[data-tatajo="7"]').before(b);
    }
    f.onsubmit = (e) => {
      e.preventDefault();
      tele.desde = f.querySelector(".tf-desde").value; tele.hasta = f.querySelector(".tf-hasta").value;
      if (tele.hasta < tele.desde) [tele.desde, tele.hasta] = [tele.hasta, tele.desde];
      cargarTele();
    };
    f.querySelector(".tf-comparar").onchange = (e) => { tele.comparar = e.target.checked; cargarTele(); };
    f.querySelectorAll("[data-tatajo]").forEach((b) => (b.onclick = () => {
      const a = b.dataset.tatajo, hoy = diaProduccionHoy();
      tele.hasta = hoy;
      tele.desde = a === "mes" ? hoy.slice(0, 8) + "01" : a === "hoy" ? hoy : sumarDias(hoy, -(Number(a) - 1));
      cargarTele();
    }));
    f.querySelector(".tf-excel").onclick = (e) =>
      descargar("/api/excel/paros?" + new URLSearchParams({ desde: tele.desde, hasta: tele.hasta }),
                `Paros_${tele.desde}_a_${tele.hasta}.xlsx`, e.currentTarget);
  }
  $("gantt-dia").onchange = (e) => { tele.dia = e.target.value; cargarGantt(); };
  armarEstaciones();
}
function periodoAnterior() {
  const n = Math.round((aFecha(tele.hasta) - aFecha(tele.desde)) / 86400000) + 1;
  const h = sumarDias(tele.desde, -1);
  return { n, desde: sumarDias(h, -(n - 1)), hasta: h };
}
function pintarFormsTele() {
  const ant = periodoAnterior();
  for (const f of document.querySelectorAll(".tele-filtros")) {
    f.querySelector(".tf-desde").value = tele.desde; f.querySelector(".tf-hasta").value = tele.hasta;
    f.querySelector(".tf-desde").max = f.querySelector(".tf-hasta").max = diaProduccionHoy();
    f.querySelector(".tf-comparar").checked = tele.comparar;
    f.querySelector(".tf-comparar").parentElement.lastChild.textContent = ant.n === 1 ? " Comparar con el día anterior" : ` Comparar con los ${ant.n} días anteriores`;
    f.querySelector(".tf-nota").textContent =
      `Días de producción de 07:00 a 07:00 · turnos: 1 = 07:00–16:30, 2 = 16:30–01:00, 3 = 01:00–07:00` +
      (tele.comparar ? ` · antes = ${diaCorto(ant.desde)} → ${diaCorto(ant.hasta)}` : "") +
      (tele.act?.fin && tele.hasta >= diaProduccionHoy() ? ` · datos hasta ${hora(tele.act.fin)}` : "");
  }
}
function mostrarTele() {
  const clave = `${tele.desde}|${tele.hasta}|${tele.comparar}`;
  if (tele.clave !== clave) return cargarTele();
  pintarTele();
}
async function cargarTele() {
  pintarFormsTele();
  const ant = periodoAnterior();
  const url = (d, h) => "/api/paros?" + new URLSearchParams({ desde: d, hasta: h });
  try {
    const [a, b] = await Promise.all([pedir(url(tele.desde, tele.hasta)),
                                      tele.comparar ? pedir(url(ant.desde, ant.hasta)).catch(() => null) : null]);
    Object.assign(tele, { act: a, ant: b, error: null, clave: `${tele.desde}|${tele.hasta}|${tele.comparar}` });
    const dias = a.por_dia.map((d) => d.dia);
    if (!dias.includes(tele.dia)) tele.dia = [...dias].reverse().find((d) => (a.por_dia.find((x) => x.dia === d).min_operando + (a.por_dia.find((x) => x.dia === d).min_no_operando || 0)) > 0) || dias.at(-1) || null;
  } catch (e) {
    Object.assign(tele, { act: null, ant: null, error: e.message, clave: "" });
  }
  pintarFormsTele();
  pintarTele();
}
function pintarTele() {
  for (const id of ["p-error", "e-error"]) {
    $(id).hidden = !tele.error;
    $(id).textContent = tele.error ? "No se pudo leer la telemetría: " + tele.error : "";
  }
  if (!tele.act) return;
  if (pestana === "paros") pintarParos(tele.act, tele.ant);
  if (pestana === "estaciones") pintarEstaciones(tele.act, tele.ant);
}

// Tarjeta con valor, cambio contra el periodo anterior y una nota.
function tarjeta(cont, et, valor, sub, ind, va, vb, clase = "") {
  const t = document.createElement("div"); t.className = "tile";
  const l = document.createElement("span"); l.className = "t-label"; l.textContent = et;
  const v = document.createElement("span"); v.className = "t-valor" + (vb === null || vb === undefined ? " gris" : clase ? " " + clase : ""); v.textContent = valor;
  t.append(l, v);
  if (ind && va !== undefined) {
    const c = cambio(ind, esNum(va) ? Number(va) : null, esNum(vb) ? Number(vb) : null);
    const ch = document.createElement("span"); ch.className = "cambio " + c.clase;
    ch.textContent = c.texto === "–" ? "sin dato anterior" : `${c.res === "–" ? "" : c.res + " · "}${c.texto}`;
    const an = document.createElement("span"); an.className = "t-antes"; an.textContent = `antes ${ind.f(va)}`;
    t.append(ch, an);
  }
  if (sub) { const s = document.createElement("span"); s.className = "t-sub"; s.textContent = sub; t.append(s); }
  cont.append(t);
}
const minTxt = (v) => (esNum(v) ? `${n0(v)} min` : "–");
const durTxt = (v) => (esNum(v) ? duracion(Math.round(v)) : "–");
const min1 = (v) => (esNum(v) ? `${n1(v)} min` : "–");
const horasTxt = (min) => (!esNum(min) ? "–" : min < 120 ? `${n0(min)} min` : `${n1(min / 60)} h`);

// ---------- PAROS
function pintarParos(k, ant) {
  const r = k.rango, a = ant?.rango, micro = k.micro_s;
  const tiles = $("p-tiles"); tiles.replaceChildren();
  const A = (c) => (a ? a[c] : undefined);
  tarjeta(tiles, "Disponibilidad", pct(r.disponibilidad), "(operando + no operando) / (tiempo − apagado − sin dato)",
          { f: pct, mejor: +1, puntos: true }, A("disponibilidad"), r.disponibilidad);
  tarjeta(tiles, "No operando", minTxt(r.min_no_operando),
          `motores parados sin falla ni apagado · tiempo disponible: no baja la disponibilidad` +
          (esNum(r.min_disponible) && r.min_disponible > 0 ? ` · ${pct(100 * r.min_no_operando / r.min_disponible)} del disponible` : ""),
          { f: minTxt, mejor: -1, u: " min" }, A("min_no_operando"), r.min_no_operando);
  tarjeta(tiles, "Minutos en falla", minTxt(r.min_falla), horasTxt(r.min_falla) + " en el periodo",
          { f: minTxt, mejor: -1, u: " min" }, A("min_falla"), r.min_falla);
  tarjeta(tiles, "Motor 4 (horno) parado", minTxt(r.min_horno),
          `aparte: no cambia la disponibilidad · ${n0(r.hornos)} paros · MTTR ${min1(r.mttr_horno)}`,
          { f: minTxt, mejor: -1, u: " min" }, A("min_horno"), r.min_horno);
  tarjeta(tiles, "Fallas", n0(r.fallas), `+ ${n0(r.microparos)} microparos de menos de ${micro} s`,
          { f: n0, mejor: -1 }, A("fallas"), r.fallas);
  tarjeta(tiles, "MTTR", min1(r.mttr_falla), `tiempo promedio de reparación · ${n0(r.fallas_mttr)} fallas cerradas`,
          { f: min1, mejor: -1, dec: 1, u: " min" }, A("mttr_falla"), r.mttr_falla);
  tarjeta(tiles, "MTBF", durTxt(r.mtbf), "tiempo disponible entre fallas",
          { f: durTxt, mejor: +1, minutos: true }, A("mtbf"), r.mtbf);

  // en qué se fue el tiempo
  const d = k.por_dia;
  graficaMulti("gp-estados", "bar", d.map((x) => diaCorto(x.dia)),
    [{ nombre: "Operando", color: "--e-oper", datos: d.map((x) => x.min_operando) },
     { nombre: "No operando (disponible)", color: "--e-noop", datos: d.map((x) => x.min_no_operando ?? 0) },
     { nombre: "Falla", color: "--e-falla", datos: d.map((x) => x.min_falla) },
     { nombre: "Apagado (planeado)", color: "--e-apag", datos: d.map((x) => x.min_apagado) },
     { nombre: "Sin dato", color: "--e-sin", datos: d.map((x) => x.min_sin_dato) }],
    (v) => `${nf0.format(v / 60)} h`, null,
    { apilado: true, max: 1440, paso: 240, ft: durTxt,
      pie: (i) => `Disponibilidad: ${pct(d[i].disponibilidad)} · ${n0(d[i].fallas)} fallas` + (d[i].min_horno ? ` · motor 4 parado ${minTxt(d[i].min_horno)} (aparte)` : "") });
  tablaDatos("tp-estados", ["Día", "Disponibilidad", "Operando", "No operando", "Falla", "Apagado", "Sin dato", "Fallas", "Motor 4 (aparte)"],
    d.map((x) => [diaCorto(x.dia), pct(x.disponibilidad), minTxt(x.min_operando), minTxt(x.min_no_operando), minTxt(x.min_falla),
                  minTxt(x.min_apagado), minTxt(x.min_sin_dato), n0(x.fallas), minTxt(x.min_horno)]));

  // por turno
  const T = [1, 2, 3], tu = (lista, t) => (lista || []).find((x) => x.turno === t) || {};
  const series = [{ nombre: "Actual", color: "--serie-actual", datos: T.map((t) => tu(k.por_turno, t).falla_por_hora ?? null) }];
  if (ant) series.unshift({ nombre: "Anterior", color: "--serie-antes", datos: T.map((t) => tu(ant.por_turno, t).falla_por_hora ?? null) });
  graficaMulti("gp-turnos", "bar", T.map((t) => `Turno ${t}`), series, (v) => `${nf1.format(v)} min/h`, null,
    { pie: (i) => { const x = tu(k.por_turno, T[i]); return `Actual: ${minTxt(x.min_falla)} de falla · disponibilidad ${pct(x.disponibilidad)}`; } });
  tablaDatos("tp-turnos", ["Turno", "Min. falla por hora", "Min. falla", "Min. motor 4", "Min. apagado", "Disponibilidad"],
    T.map((t) => { const x = tu(k.por_turno, t); return [`Turno ${t}`, n1(x.falla_por_hora), n0(x.min_falla), n0(x.min_horno), n0(x.min_apagado), pct(x.disponibilidad)]; }));

  // histograma
  graficaMulti("gp-duracion", "bar", ["< 1 min", "1–5", "5–15", "15–30", "30–60", "> 60 min"],
    [{ nombre: "Fallas", color: "--e-falla", datos: k.histograma }], (v) => nf0.format(v), null, { enteros: true });

  pintarCalor(k);
  const sel = $("gantt-dia"); sel.replaceChildren();
  for (const x of [...d].reverse()) sel.add(new Option(diaCorto(x.dia) + " " + x.dia.slice(0, 4), x.dia));
  sel.value = tele.dia || "";
  cargarGantt();

  // fallas más largas
  const tb = $("p-top").querySelector("tbody");
  if (!k.top.length) filaVacia(tb, 6, "No hubo fallas en el periodo");
  else {
    tb.replaceChildren();
    const fh = (ts) => `${ts.slice(8, 10)}/${ts.slice(5, 7)} ${ts.slice(11, 16)}`;
    for (const x of k.top) {
      const tr = document.createElement("tr");
      const notas = [x.abierto ? "en curso" : "", x.recup ? "◐ recuperado" : "", x.estimado ? "inicio estimado" : ""].filter(Boolean).join(" · ");
      tr.append(td(CLASES[x.clase].nombre, "tag"), td(fh(x.inicio), "num"), td(x.abierto ? "–" : fh(x.fin), "num"),
                td(durTxt(x.minutos), "num"), td(x.turno, "num"), td(notas));
      tb.append(tr);
    }
  }

  // calidad de los datos
  $("p-calidad-res").textContent = `· cobertura ${pct(r.cobertura)} · ${n0(r.recuperados)} cierres recuperados (${n0(r.min_recuperados)} min) · ${n0(r.estimados)} inicios estimados`;
  $("p-calidad-det").textContent =
    `Sin dato: ${minTxt(r.min_sin_dato)} (horas sin histórico del colector o sin envíos por más de 10 min). ` +
    `Cierre recuperado: el ciclo se cerró sin ver el final; su duración es la mínima conocida y no entra al MTTR ni al histograma. ` +
    `Inicio estimado: el colector empezó con el ciclo ya en curso. ` +
    (r.abiertos_sin_cambio ? `${n0(r.abiertos_sin_cambio)} ciclo(s) abierto(s) sin cambios en su timer: se cuentan solo hasta su última actualización. ` : "") +
    `Microparo: falla de menos de ${micro} s (cuenta en minutos en falla, no en Fallas ni en el MTTR).`;
}

function rgba(hex, a) {
  const m = /^#?([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(hex.trim());
  return m ? `rgba(${parseInt(m[1], 16)},${parseInt(m[2], 16)},${parseInt(m[3], 16)},${a})` : hex;
}
function pintarCalor(k) {
  const HORAS = [...Array(24).keys()].map((i) => (i + 7) % 24), MAX = 30;
  const m = new Map(k.calor.map((x) => [`${x.dia}|${x.hora}`, x]));
  const color = css("--e-falla"), t = $("calor");
  t.replaceChildren();
  const cab = document.createElement("tr"); cab.append(document.createElement("th"));
  for (const h of HORAS) { const th = document.createElement("th"); th.textContent = String(h).padStart(2, "0"); cab.append(th); }
  t.append(cab);
  for (const d of k.por_dia) {
    const tr = document.createElement("tr");
    const th = document.createElement("th"); th.className = "dia"; th.textContent = diaCorto(d.dia); th.title = "Ver su línea de tiempo";
    th.onclick = () => { tele.dia = d.dia; $("gantt-dia").value = d.dia; cargarGantt(); $("gantt").scrollIntoView({ behavior: "smooth", block: "center" }); };
    tr.append(th);
    for (const h of HORAS) {
      const x = m.get(`${d.dia}|${h}`), v = x ? x.min_falla : 0;
      const c = document.createElement("td");
      if (v > 0) { c.className = "dato"; c.style.background = rgba(color, Math.max(0.12, Math.min(1, v / MAX)).toFixed(2));
                   c.title = `${diaCorto(d.dia)} ${String(h).padStart(2, "0")}:00 · ${n1(x.min_falla)} min falla` + (x.min_horno ? ` · motor 4: ${n1(x.min_horno)} min` : ""); }
      tr.append(c);
    }
    t.append(tr);
  }
  const cl = $("calor-clave"); cl.replaceChildren("0 min");
  for (const v of [2, 8, 15, 30]) { const i = document.createElement("i"); i.style.background = rgba(color, Math.max(0.12, v / MAX)); cl.append(i); }
  cl.append(`${MAX}+ min en la hora`);
}

async function cargarGantt() {
  const g = $("gantt");
  if (!tele.dia) { g.textContent = "Sin días en el periodo"; return; }
  try {
    const D = await pedir("/api/paros/dia?dia=" + tele.dia);
    $("gantt-nota").textContent = `${diaCorto(D.dia)} 07:00 → ${diaCorto(sumarDias(D.dia, 1))} 07:00 · un renglón por estado · pasa el mouse para ver cada ciclo`;
    g.replaceChildren();
    const orden = ["falla", "horno", "apagado", "no_operando", "carga_activa", "carga_inactiva", "descarga_activa", "descarga_inactiva"];
    for (const cl of orden) {
      const fila = document.createElement("div"); fila.className = "fila";
      const et = document.createElement("span"); et.className = "nota"; et.style.margin = "0";
      const cv = document.createElement("span"); cv.className = "clave"; cv.style.background = css(CLASES[cl].color);
      et.append(cv, CLASES[cl].nombre);
      const pista = document.createElement("div"); pista.className = "pista";
      for (const c of D.ciclos.filter((x) => x.clase === cl)) {
        const s = document.createElement("div"); s.className = "seg";
        s.style.left = `${(c.ini_min / 1440) * 100}%`; s.style.width = `${((c.fin_min - c.ini_min) / 1440) * 100}%`;
        s.style.background = css(CLASES[cl].color);
        s.title = `${CLASES[cl].nombre}: ${c.inicio} → ${c.abierto ? "en curso" : c.fin} · ${durTxt(c.minutos)}${c.recup ? " · cierre recuperado" : ""}`;
        pista.append(s);
      }
      if (D.dato_min < 1440) { const f = document.createElement("div"); f.className = "futuro"; f.style.left = `${(D.dato_min / 1440) * 100}%`; f.title = "Sin datos todavía"; pista.append(f); }
      fila.append(et, pista); g.append(fila);
    }
    const eje = document.createElement("div"); eje.className = "eje";
    const marcas = document.createElement("div");
    for (const h of ["07:00", "10:00", "13:00", "16:00", "19:00", "22:00", "01:00", "04:00", "07:00"]) { const sp = document.createElement("span"); sp.textContent = h; marcas.append(sp); }
    eje.append(document.createElement("div"), marcas); g.append(eje);
  } catch (e) { g.textContent = "No se pudo leer la línea de tiempo: " + e.message; }
}

// ---------- ESTACIONES
function graficaPuntos(id, puntos, ex, ey) {
  const g = graficas[id];
  if (g) { g.data.datasets[0].data = puntos; g.update(); return; }
  const texto2 = css("--texto-2"), rejilla = css("--rejilla"), superficie = css("--superficie"), texto = css("--texto");
  graficas[id] = new Chart($(id), {
    type: "scatter",
    data: { datasets: [{ data: puntos, backgroundColor: rgba(css("--e-oper"), 0.55), pointRadius: 3.5, pointHoverRadius: 6 }] },
    options: {
      responsive: true, maintainAspectRatio: false, animation: { duration: 250 },
      plugins: { legend: { display: false },
        tooltip: { backgroundColor: superficie, titleColor: texto, bodyColor: texto2, borderColor: rejilla, borderWidth: 1, padding: 10, displayColors: false,
                   callbacks: { label: (c) => `${n1(c.raw.x)} min inactiva · ${n0(c.raw.y)} cargas` } } },
      scales: {
        x: { beginAtZero: true, max: 60, grid: { color: rejilla }, border: { color: rejilla }, ticks: { color: texto2 }, title: { display: true, text: ex, color: texto2 } },
        y: { beginAtZero: true, grid: { color: rejilla }, border: { display: false }, ticks: { color: texto2, precision: 0 }, title: { display: true, text: ey, color: texto2 } },
      },
    },
  });
}
// Las dos estaciones tienen la MISMA estructura: se arman con la misma plantilla.
const ESTACIONES = {
  c: { titulo: "Estación de carga", nota: "Activa = cargando · inactiva (stand) = sin cargar · solo con la máquina encendida",
       verbo: "cargar", pasado: "cargó", carritos: "carritos cargados", donde: "la carga" },
  d: { titulo: "Estación de descarga", nota: "Activa = descargando · inactiva (stand by) = sin descargar · solo con la máquina encendida",
       verbo: "descargar", pasado: "descargó", carritos: "carritos descargados", donde: "la descarga" },
};
function armarEstaciones() {
  for (const [e, E] of Object.entries(ESTACIONES)) {
    const c = $("est-" + e); c.replaceChildren();
    c.innerHTML = `
      <div class="est-cab"><h3></h3><p class="nota"></p></div>
      <div class="tiles" id="${e}-tiles"></div>
      <h4>Activa contra inactiva, por turno</h4>
      <p class="nota">Porcentaje del tiempo con estado de la estación</p>
      <div class="lienzo"><canvas id="${e}-uso" role="img"></canvas></div>
      <details><summary>Ver datos</summary><div class="tabla-caja"><table class="tabla" id="${e}-tuso"></table></div></details>
      <h4>Histórico por día</h4>
      <p class="nota">Minutos activa e inactiva de cada día de producción, con la máquina encendida · el recuadro del mouse dice el uso del día</p>
      <div class="lienzo"><canvas id="${e}-hist" role="img"></canvas></div>
      <details><summary>Ver datos</summary><div class="tabla-caja"><table class="tabla" id="${e}-thist"></table></div></details>
      <h4>Validación del tag</h4>
      <p class="nota">Ciclos "activa" de la telemetría contra carritos registrados en cargas_carrier</p>
      <table class="tabla validacion" id="${e}-validacion"><tbody></tbody></table>
      <details><summary>Por día</summary><div class="tabla-caja"><table class="tabla" id="${e}-tvalidacion"></table></div></details>`;
    c.querySelector("h3").textContent = E.titulo;
    c.querySelector(".est-cab .nota").textContent = E.nota;
    for (const [id, t] of [["uso", "activa contra inactiva por turno"], ["hist", "histórico por día"]])
      $(`${e}-${id}`).setAttribute("aria-label", `${E.titulo}: ${t}`);
  }
}
function pintarEstaciones(k, ant) {
  const r = k.rango, a = ant?.rango, nDias = k.por_dia.length || 1;
  for (const [e, E] of Object.entries(ESTACIONES)) {
    const K = (c) => r[`${e}_${c}`], A = (c) => (a ? a[`${e}_${c}`] : undefined);
    const tiles = $(`${e}-tiles`); tiles.replaceChildren();
    tarjeta(tiles, "Uso de la estación", pct(K("uso")),
            "activa / (activa + inactiva), con la máquina encendida" +
            (K("min_apagada") > 0 ? ` · no se cuentan ${horasTxt(K("min_apagada"))} con la máquina apagada` : ""),
            { f: pct, mejor: +1, puntos: true }, A("uso"), K("uso"));
    tarjeta(tiles, "Inactiva con la línea operando", minTxt(K("min_inactiva_operando")),
            `${horasTxt(K("min_inactiva_operando"))} en que pudo ${E.verbo} y no ${E.pasado}`,
            { f: minTxt, mejor: -1, u: " min" }, A("min_inactiva_operando"), K("min_inactiva_operando"));

    // activa contra inactiva, por turno (100 %)
    const T = [1, 2, 3], tu = (t) => k.por_turno.find((x) => x.turno === t) || {};
    const pa = (t) => { const x = tu(t), sm = (x[`${e}_min_activa`] || 0) + (x[`${e}_min_inactiva`] || 0); return sm ? 100 * x[`${e}_min_activa`] / sm : null; };
    graficaMulti(`${e}-uso`, "bar", T.map((t) => `Turno ${t}`),
      [{ nombre: "Activa", color: "--e-oper", datos: T.map((t) => (pa(t) === null ? null : Math.round(pa(t) * 10) / 10)) },
       { nombre: "Inactiva", color: "--e-inactiva", datos: T.map((t) => (pa(t) === null ? null : Math.round((100 - pa(t)) * 10) / 10)) }],
      (v) => `${nf0.format(v)} %`, null,
      { apilado: true, max: 100, paso: 20, ft: (v) => `${nf1.format(v)} %`,
        pie: (i) => { const x = tu(T[i]); return `Activa ${minTxt(x[`${e}_min_activa`])} · inactiva ${minTxt(x[`${e}_min_inactiva`])}`; } });
    tablaDatos(`${e}-tuso`, ["Turno", "Uso", "Min. activa", "Min. inactiva"],
      T.map((t) => [`Turno ${t}`, pct(tu(t)[`${e}_uso`]), n0(tu(t)[`${e}_min_activa`]), n0(tu(t)[`${e}_min_inactiva`])]));

    // histórico por día (solo máquina encendida)
    const d = k.por_dia;
    graficaMulti(`${e}-hist`, "bar", d.map((x) => diaCorto(x.dia)),
      [{ nombre: "Activa", color: "--e-oper", datos: d.map((x) => x[`${e}_min_activa`]) },
       { nombre: "Inactiva", color: "--e-inactiva", datos: d.map((x) => x[`${e}_min_inactiva`]) }],
      (v) => `${nf0.format(v / 60)} h`, null,
      { apilado: true, ft: minTxt, sugMax: 480, paso: 240,
        pie: (i) => `Uso del día: ${pct(d[i][`${e}_uso`])} · inactiva con la línea operando ${minTxt(d[i][`${e}_min_inactiva_operando`])}` +
                    (d[i][`${e}_min_apagada`] > 0 ? ` · ${minTxt(d[i][`${e}_min_apagada`])} con la máquina apagada (no cuentan)` : "") });
    tablaDatos(`${e}-thist`, ["Día", "Uso", "Min. activa", "Min. inactiva", "Inactiva operando", "Apagada (no cuenta)"],
      d.map((x) => [diaCorto(x.dia), pct(x[`${e}_uso`]), n0(x[`${e}_min_activa`]), n0(x[`${e}_min_inactiva`]),
                    n0(x[`${e}_min_inactiva_operando`]), n0(x[`${e}_min_apagada`])]));

    // validación del tag
    const ca = K("ciclos_activa"), cr = K("carritos");
    const coinc = Math.max(ca, cr) ? 100 * Math.min(ca, cr) / Math.max(ca, cr) : null;
    const vt = $(`${e}-validacion`).querySelector("tbody"); vt.replaceChildren();
    for (const [et, v] of [["Ciclos activa (telemetría)", n0(ca)], [`Carritos en cargas_carrier (${E.carritos})`, n0(cr)],
                           ["Coincidencia", esNum(coinc) ? `${nf1.format(coinc)} %${coinc >= 95 ? " ✓" : ""}` : "–"],
                           ["Veces que quedó inactiva", `${n0(K("ciclos_inactiva"))} · ${n1(K("ciclos_inactiva") / nDias)} por día`]]) {
      const tr = document.createElement("tr"); tr.append(td(et), td(v)); vt.append(tr);
    }
    tablaDatos(`${e}-tvalidacion`, ["Día", "Ciclos activa", "Carritos", "Diferencia"],
      d.map((x) => [diaCorto(x.dia), n0(x[`${e}_ciclos_activa`]), n0(x[`${e}_carritos`]), n0(x[`${e}_ciclos_activa`] - x[`${e}_carritos`])]));
  }
}

// ------------------------------------------------------------------ PERFILES Y LIGAS
// Qué pestañas ve esta visita: lo decide el servidor (config.perfil). Aquí solo se ocultan los botones.
const NOMBRES_PEST = { tablero: "Tablero", comparativo: "Comparativo", estaciones: "Estaciones", paros: "Paros", motores: "Motores", ubicacion: "Ubicación",
                       tendencias: "Tendencias (producción)", tiempos: "Tiempos muertos", tendmaq: "Tendencias (mantenimiento)", planmant: "Intervenciones y planeación" };
const NOMBRES_CORTOS = { tendencias: "Tendencias", tendmaq: "Tendencias", planmant: "Planeación" };
NOMBRES_PEST.resumen = "Resumen del turno";   // dentro de su grupo
// Producción y Mantenimiento > Phoenix (lo del conveyor). Los hornos (GAT, ...) son otros apartados de Mantenimiento.
const GRUPO_PROD = ["tablero", "comparativo", "estaciones", "ubicacion", "tendencias", "tiempos"], GRUPO_MAQ = ["paros", "motores", "tendmaq"];
const puede = (p) => (config.perfil?.pestanas || PESTANAS).includes(p);
const verPhoenix = () => GRUPO_MAQ.some(puede);
/** Apartados de Mantenimiento que vienen de las máquinas de hornos: uno por grupo (GAT = Secado + Curado) o por máquina sin grupo. */
function apartadosHornos() {
  const out = [];
  for (const m of config.maquinasHornos || []) {
    if (!puede(m.clave)) continue;
    const u = m.grupoClave || m.clave;
    let a = out.find((x) => x.u === u);
    if (!a) out.push(a = { u, nombre: m.grupoClave ? m.grupo : m.nombre, maquinas: [] });
    a.maquinas.push(m);
  }
  return out;
}
const unidadHornos = (clave) => {
  if (clave === "gas" && config.gas) return config.gas.grupo;      // pestaña Gas: dentro de su grupo (GAT)
  if (String(clave).startsWith("tend-")) return clave.slice(5);       // pestaña Tendencias de los hornos (hornos_tend.js)
  const m = (config.maquinasHornos || []).find((x) => x.clave === clave); return m ? m.grupoClave || m.clave : clave;
};
const nombreApartado = (u) => apartadosHornos().find((a) => a.u === u)?.nombre || u;
function botonApartado(texto, u, alTocar) {
  const b = document.createElement("button"); b.type = "button"; b.textContent = texto; if (u) b.dataset.u = u; b.onclick = alTocar; return b;
}
function aplicarPestanas() {
  for (const p of PESTANAS) $("pest-" + p).hidden = !puede(p);
  const hs = apartadosHornos();
  const prod = GRUPO_PROD.some(puede), maq = verPhoenix() || hs.length > 0;
  $("g-prod").hidden = !prod; $("g-maq").hidden = !maq; $("g-sep").hidden = !(prod && maq);
  $("pest-phoenix").hidden = $("seg-phoenix").hidden = $("mant-phoenix").hidden = !verPhoenix();
  $("pest-reportes").hidden = !puede("tendmaq");             // Reportes usa los datos de Tendencias de mantenimiento
  // Apartados de hornos (GAT, ...): un botón arriba y otro en la segunda barra.
  $("nav-hornos").replaceChildren(...hs.map((a) => {
    const b = botonApartado(a.nombre, a.u, () => entrarMaquina(a.u, false));
    b.setAttribute("role", "tab"); b.setAttribute("aria-selected", "false"); b.title = a.maquinas.map((m) => m.pestana || m.nombre).join(", ");
    return b;
  }));
  $("sub-seg").replaceChildren($("seg-phoenix"), ...hs.map((a) => botonApartado(a.nombre, a.u, () => entrarMaquina(a.u, false))));
  $("sub-seg").hidden = (verPhoenix() ? 1 : 0) + hs.length < 2;
  const pf = config.perfil;
  $("perfil").hidden = !pf || pf.admin;
  if (pf && !pf.admin) $("perfil").innerHTML = `Perfil: <b>${String(pf.nombre).replace(/[<>&]/g, "")}</b>`;
  $("pest-config").hidden = !config.accesos || !pf?.admin;   // solo en la compu de la página (sin liga)
  if (!puede("tablero")) { $("fijar-abrir").hidden = true; $("fd-abrir").hidden = true; }
}
// Sin liga válida, o un perfil sin pestañas: no se muestra nada.
function paginaSinAcceso() {
  const pf = config.perfil;
  if (!pf || (pf.valido && pf.pestanas.length)) return false;
  document.body.classList.remove("en-menu"); $("menu-maq").hidden = true; $("btn-maq").hidden = true;
  document.querySelector("main").hidden = true; document.querySelector(".pestanas").hidden = true;
  $("tele-barra").hidden = true; $("aviso").hidden = true;
  $("liga-mala").hidden = false;
  $("liga-mala-tit").textContent = pf.valido ? "Esta página necesita una liga" : "Esta liga ya no es válida";
  $("liga-mala-txt").textContent = pf.valido
    ? "Pídele tu liga a quien administra la página."
    : "La clave de esta liga se cambió. Pídele la liga nueva a quien administra la página.";
  $("estado").hidden = true;
  return true;
}

// Panel "Accesos…": perfiles, sus pestañas y sus ligas.
let accEdicion = null;
function pintarAccesos() {
  const A = accEdicion, tb = $("acc-filas"); tb.replaceChildren();
  // Encabezado en dos renglones: la máquina arriba (Conveyor, Groover 1, ...) y sus pestañas abajo.
  const cab = $("acc-cab"); cab.replaceChildren();
  const r1 = document.createElement("tr"), r2 = document.createElement("tr");
  const th = (fila, t, c, extra = {}) => { const x = document.createElement("th"); x.textContent = t; if (c) x.className = c;
    Object.assign(x, extra); fila.append(x); return x; };
  th(r1, "Perfil", "", { rowSpan: 2 });
  // Conveyor: Producción | Mantenimiento · Phoenix | Mantenimiento · GAT (hornos) | otras máquinas (Groover 1, ...)
  const prod = PESTANAS.filter((p) => GRUPO_PROD.includes(p) && A.pestanas.includes(p));
  const pho = [...PESTANAS.filter((p) => GRUPO_MAQ.includes(p) && A.pestanas.includes(p)),
               ...(A.pestanas.includes("planmant") ? ["planmant"] : [])];      // permiso de planeación (no es pestaña): va con Phoenix
  const extra = A.pestanas.filter((p) => !PESTANAS.includes(p) && p !== "planmant");
  const hornos = extra.filter((p) => window.esHornos?.(p)), focos = extra.filter((p) => !window.esHornos?.(p));
  if (prod.length) th(r1, "Conveyor · Producción", "c acc-maq", { colSpan: prod.length });
  if (pho.length) th(r1, "Conveyor · Mantenimiento · Phoenix", "c acc-maq", { colSpan: pho.length });
  for (let i = 0; i < hornos.length;) {                         // GAT: Secado y Curado bajo un solo encabezado
    const g = window.grupoHornos?.(hornos[i]); let n = 1;
    while (g && i + n < hornos.length && window.grupoHornos?.(hornos[i + n]) === g) n++;
    th(r1, "Conveyor · Mantenimiento · " + (g || NOMBRES_PEST[hornos[i]] || hornos[i]), "c acc-maq", { colSpan: n }); i += n;
  }
  for (const p of focos) th(r1, NOMBRES_PEST[p] || p, "c acc-maq");
  th(r1, "Liga para compartir", "", { rowSpan: 2 }); th(r1, "", "", { rowSpan: 2 });
  for (const p of [...prod, ...pho]) th(r2, NOMBRES_CORTOS[p] || NOMBRES_PEST[p] || p, "c",
    p === "planmant" ? { title: "Intervenciones con varios trabajos, planear la próxima y ¿por qué se interviene? (Tendencias de mantenimiento)" } : {});
  for (const p of hornos) { const sub = window.pestanaHornos(p);
    th(r2, sub, "c", { title: `${NOMBRES_PEST[p] || p}: pestaña ${sub} (Conveyor > Mantenimiento)` }); }
  for (const p of focos) th(r2, p === "resumen" ? "Ver" : "Estados", "c", { title: p === "resumen" ? "Resumen del turno: su tarjeta en el menú (en el resumen solo ve las máquinas que tiene)" : `${NOMBRES_PEST[p] || p}: pestaña Estados y su tarjeta en el menú` });
  cab.append(r1, r2);
  A.pestanas = [...prod, ...pho, ...hornos, ...focos];             // mismo orden que las columnas
  const fila = (nombreHtml, pestanas, liga, acciones, alCambiar) => {
    const tr = document.createElement("tr");
    const c0 = document.createElement("td"); c0.append(nombreHtml); tr.append(c0);
    for (const p of A.pestanas) {
      const c = document.createElement("td"); c.className = "c";
      const k = document.createElement("input"); k.type = "checkbox"; k.checked = pestanas.includes(p);
      k.setAttribute("aria-label", NOMBRES_PEST[p]); k.onchange = () => alCambiar(p, k.checked);
      c.append(k); tr.append(c);
    }
    const cl = document.createElement("td"); cl.append(liga); tr.append(cl);
    const ca = document.createElement("td"); ca.className = "acc-acciones"; ca.append(...acciones); tr.append(ca);
    tb.append(tr);
  };
  const boton = (t, f) => { const b = document.createElement("button"); b.type = "button"; b.className = "btn-sec"; b.textContent = t; b.onclick = f; return b; };
  const marcarPest = (lista, p, si) => { const i = lista.indexOf(p); if (si && i < 0) lista.push(p); if (!si && i >= 0) lista.splice(i, 1); };
  A.perfiles.forEach((pf, i) => {
    const n = document.createElement("input"); n.type = "text"; n.value = pf.nombre; n.className = "acc-nombre"; n.maxLength = 40;
    n.oninput = () => (pf.nombre = n.value);
    const liga = document.createElement("span"); liga.className = "liga";
    liga.textContent = pf.clave ? `${A.direccion}/#p=${pf.clave}` : "(se crea al guardar)";
    const copiar = boton("Copiar", async () => {
      try { await navigator.clipboard.writeText(liga.textContent); copiar.textContent = "Copiada ✓"; }
      catch { const r = document.createRange(); r.selectNodeContents(liga); getSelection().removeAllRanges(); getSelection().addRange(r); copiar.textContent = "Ctrl+C"; }
      setTimeout(() => (copiar.textContent = "Copiar"), 2000);
    });
    copiar.disabled = !pf.clave;
    fila(n, pf.pestanas, liga, [copiar,
      boton("Nueva clave", () => { pf.clave = ""; pintarAccesos(); $("acc-msg").textContent = `La liga de "${pf.nombre}" cambia al guardar: la anterior deja de funcionar.`; }),
      boton("Quitar", () => { A.perfiles.splice(i, 1); pintarAccesos(); })],
      (p, si) => marcarPest(pf.pestanas, p, si));
  });
  const n = document.createElement("span"); n.innerHTML = "<b>Sin liga</b><br><span class='nota'>quien abre sin clave</span>";
  const liga = document.createElement("span"); liga.className = "liga"; liga.textContent = A.direccion;
  const nota = document.createElement("span"); nota.className = "nota"; nota.textContent = "(se puede dejar sin ninguna)";
  fila(n, A.sinLiga, liga, [nota], (p, si) => marcarPest(A.sinLiga, p, si));
}
$("pest-config").onclick = () => {
  if (!$("acc").hidden) { $("acc").hidden = true; return; }
  const a = config.accesos;
  $("acc-dir").value = a.direccion;
  $("acc-dirs").replaceChildren(...(a.direcciones || []).map((x) => new Option(x, x)));
  accEdicion = { direccion: a.direccion, pestanas: a.pestanas, sinLiga: [...a.sinLiga],
                 perfiles: a.perfiles.map((p) => ({ nombre: p.nombre, clave: p.clave, pestanas: [...p.pestanas] })) };
  $("acc-clave-caja").hidden = !config.requiereClave; $("acc-clave").value = "";
  $("acc-msg").textContent = ""; $("acc-msg").className = "nota";
  pintarAccesos(); $("acc").hidden = false;
  $("acc").scrollIntoView({ behavior: "smooth", block: "start" });
};
$("acc-dir").oninput = () => { if (accEdicion) { accEdicion.direccion = $("acc-dir").value.trim().replace(/\/+$/, ""); pintarAccesos(); } };
$("acc-agregar").onclick = () => { accEdicion.perfiles.push({ nombre: `Perfil ${accEdicion.perfiles.length + 1}`, clave: "", pestanas: ["tablero"] }); pintarAccesos(); };
$("acc-cancelar").onclick = () => { $("acc").hidden = true; };
$("acc-guardar").onclick = async () => {
  const b = $("acc-guardar"); b.disabled = true;
  try {
    const r = await fetch("/api/accesos", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ perfiles: accEdicion.perfiles, sinLiga: accEdicion.sinLiga, clave: $("acc-clave").value,
                             direccion: $("acc-dir").value.trim() }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || `Error ${r.status}`);
    config.accesos = d;
    accEdicion.perfiles = d.perfiles.map((p) => ({ nombre: p.nombre, clave: p.clave, pestanas: [...p.pestanas] }));
    accEdicion.sinLiga = [...d.sinLiga]; accEdicion.direccion = d.direccion; $("acc-dir").value = d.direccion;
    pintarAccesos();
    $("acc-msg").textContent = "Guardado. Ya puedes copiar las ligas."; $("acc-msg").className = "nota";
  } catch (e) { $("acc-msg").textContent = e.message; $("acc-msg").className = "nota error-texto"; }
  finally { b.disabled = false; }
};

// ------------------------------------------------------------------ PESTAÑAS
const PESTANAS = ["tablero", "comparativo", "estaciones", "ubicacion", "tendencias", "tiempos", "paros", "motores", "tendmaq"];
let pestana = "tablero", ultimaPhoenix = "paros";
const hayMantenimiento = () => verPhoenix() || apartadosHornos().length > 0;
// "mantenimiento" = pantalla para escoger apartado; "phoenix" = la última pestaña de Phoenix que se vio;
// "reportes" = Phoenix > Reportes (no es una pestaña del servidor: la ve quien tiene Tendencias de mantenimiento).
const ESPECIALES = ["mantenimiento", "reportes"];
const puedeVer = (p) => (p === "reportes" ? puede("tendmaq") : puede(p));
function mostrarPestana(nombre) {
  if (nombre === "phoenix") nombre = puedeVer(ultimaPhoenix) ? ultimaPhoenix : GRUPO_MAQ.find(puede) || "mantenimiento";
  if (nombre === "reportes" && !puede("tendmaq")) nombre = "";
  if (nombre === "mantenimiento" && !hayMantenimiento()) nombre = "";
  if (nombre === "mantenimiento") {                    // un solo apartado: se abre directo, sin la pantalla de escoger
    const hs = apartadosHornos();
    if (!hs.length) nombre = GRUPO_MAQ.find(puede);
    else if (!verPhoenix() && hs.length === 1) { entrarMaquina(hs[0].u, false); return; }
  }
  if (!ESPECIALES.includes(nombre) && (!PESTANAS.includes(nombre) || !puede(nombre))) nombre = PESTANAS.find(puede) || "tablero";
  pestana = nombre;
  const enPhoenix = GRUPO_MAQ.includes(nombre) || nombre === "reportes";
  if (enPhoenix) ultimaPhoenix = nombre;
  for (const p of PESTANAS) {
    $("tab-" + p).hidden = p !== nombre;
    $("pest-" + p).setAttribute("aria-selected", String(p === nombre));
  }
  $("tab-mantenimiento").hidden = nombre !== "mantenimiento";
  $("tab-reportes").hidden = nombre !== "reportes";
  $("pest-reportes").setAttribute("aria-selected", String(nombre === "reportes"));
  marcarMantenimiento(nombre === "mantenimiento" ? "inicio" : enPhoenix ? "phoenix" : null);
  if (nombre === "mantenimiento") pintarMantenimiento();
  if (nombre === "reportes") window.mostrarReportes?.();                       // reportes.js
  if (!document.body.classList.contains("en-menu"))
    history.replaceState(history.state, "", location.pathname + location.search + hashDePestana(nombre, false));
  if (nombre === "comparativo" && !cmp.cargado) cargarComparativo();
  if (nombre === "paros" || nombre === "estaciones") mostrarTele();
  if (nombre === "motores" && window.mostrarMotores) window.mostrarMotores();   // motores.js
  if (nombre === "ubicacion" && window.mostrarUbicacion) window.mostrarUbicacion();   // ubicacion.js
  window.mostrarTiempos?.(nombre === "tiempos");                                    // tiempos.js (deja de refrescar al salir)
  if (nombre === "tendencias" && window.mostrarTendencias) window.mostrarTendencias("tp");   // tendencias.js (producción)
  if (nombre === "tendmaq" && window.mostrarTendencias) window.mostrarTendencias("tm");      // tendencias.js (mantenimiento)
}
// Desde los hornos (otra vista) hay que volver al conveyor; desde el conveyor solo se cambia de pestaña.
function irA(p) {
  if (document.body.classList.contains("en-hornos")) entrarMaquina(p, false); else mostrarPestana(p);
}
for (const p of PESTANAS) $("pest-" + p).onclick = () => irA(p);
$("pest-reportes").onclick = () => irA("reportes");
$("g-maq").onclick = () => irA("mantenimiento");
$("pest-phoenix").onclick = $("seg-phoenix").onclick = () => irA("phoenix");
$("mant-phoenix").onclick = (e) => { e.preventDefault(); irA("phoenix"); };

/** Marca arriba qué está abierto y muestra la segunda barra. modo: null (Producción), "inicio" (escoger apartado),
 *  "phoenix" o la clave de un apartado de hornos (gat). */
function marcarMantenimiento(modo) {
  $("g-maq").setAttribute("aria-selected", String(modo === "inicio"));
  $("pest-phoenix").setAttribute("aria-selected", String(modo === "phoenix"));
  for (const b of $("nav-hornos").children) b.setAttribute("aria-selected", String(b.dataset.u === modo));
  const sub = !!modo && modo !== "inicio";
  $("sub-mant").hidden = !sub;
  if (sub) {
    for (const b of $("sub-seg").children) b.setAttribute("aria-pressed", String((b.dataset.u || "phoenix") === modo));
    $("sub-pho").hidden = modo !== "phoenix"; $("sub-ho").hidden = modo === "phoenix";
  }
  ponerMigas(modo);
}
/** Lo llama hornos.js al abrir Secado / Curado: el conveyor se ve con GAT marcado. */
window.marcarHornos = (clave) => {
  for (const p of [...PESTANAS, "reportes"]) $("pest-" + p).setAttribute("aria-selected", "false");
  marcarMantenimiento(unidadHornos(clave));
};
// Arriba: Conveyor / Mantenimiento / Phoenix (cada parte regresa a su nivel)
function ponerMigas(modo) {
  const n = $("maq-nombre"); n.classList.add("migas");
  if (!modo) { n.textContent = "Conveyor"; return; }
  const liga = (t, f) => { const a = document.createElement("a"); a.href = "#"; a.textContent = t; a.onclick = (e) => { e.preventDefault(); f(); }; return a; };
  const sep = () => { const x = document.createElement("span"); x.className = "maq-sep"; x.textContent = "/"; return x; };
  const partes = [liga("Conveyor", () => irA(GRUPO_PROD.find(puede) || "mantenimiento")), sep()];
  if (modo === "inicio") partes.push(document.createTextNode("Mantenimiento"));
  else partes.push(liga("Mantenimiento", () => irA("mantenimiento")), sep(),
                   document.createTextNode(modo === "phoenix" ? "Phoenix" : nombreApartado(modo)));
  n.replaceChildren(...partes);
}
// Pantalla "Mantenimiento: elige un apartado": tarjeta de Phoenix (estado de la línea) y las de los hornos (hornos.js).
function pintarMantenimiento() {
  const L = RESUMEN.linea, pe = $("mp-estado");
  pe.className = "pill " + (L ? L.pc : "gris");
  pe.lastElementChild.textContent = L ? L.texto : "Cargando…";
  $("mp-falla").textContent = L && esNum(L.falla) ? n0(L.falla) : "–";
  $("mp-motores").textContent = L?.motores?.total ? `${L.motores.encendidos} de ${L.motores.total}` : "–";
  $("mp-horno").textContent = L && esNum(L.horno) ? n0(L.horno) : "–";
  $("mp-pest").textContent = [...GRUPO_MAQ.filter(puede).map((p) => NOMBRES_CORTOS[p] || NOMBRES_PEST[p]), ...(puede("tendmaq") ? ["Reportes"] : [])].join(" · ");
  $("mant-phoenix").href = hashDePestana("phoenix", false) || "#phoenix";
  window.pintarMenuHornos?.();                                // GAT, ... (hornos.js)
}

// ------------------------------------------------------------------ MENÚ DE MÁQUINAS
// Pantalla de inicio. Por ahora solo hay una máquina (Conveyor); al entrar se ven sus pestañas.
// La tarjeta solo muestra datos de lo que el perfil puede ver.
const RESUMEN = { activos: null, djsDia: null, linea: null };
window.RESUMEN = RESUMEN;
const enMenu = () => document.body.classList.contains("en-menu");
function pintarMenu() {
  const L = RESUMEN.linea;
  const pe = $("mq-estado");
  pe.className = "pill " + (L ? L.pc : "gris");
  pe.lastElementChild.textContent = L ? L.texto : "Cargando…";
  const verCarritos = puede("tablero") || puede("ubicacion");
  $("mq-c-carritos").hidden = !verCarritos; $("mq-c-djs").hidden = !verCarritos;
  $("mq-carritos").textContent = n0(RESUMEN.activos);
  $("mq-djs").textContent = n0(RESUMEN.djsDia);
  $("mq-falla").textContent = L && esNum(L.falla) ? n0(L.falla) : "–";
  const lista = (g) => g.filter(puede).map((p) => NOMBRES_CORTOS[p] || NOMBRES_PEST[p]).join(" · ");
  $("mq-prod").textContent = lista(GRUPO_PROD); $("mq-t-prod").hidden = $("mq-prod").hidden = !lista(GRUPO_PROD);
  // Mantenimiento: "Phoenix: Paros · Motores · Tendencias" y un renglón por apartado de hornos ("GAT: Secado · Curado")
  const renglones = [];
  if (verPhoenix()) renglones.push(["Phoenix", lista(GRUPO_MAQ) + (puede("tendmaq") ? " · Reportes" : "")]);
  for (const a of apartadosHornos()) renglones.push([a.nombre, a.maquinas.map((m) => (m.grupoClave ? m.pestana : m.nombre)).join(" · ")]);
  $("mq-maq").replaceChildren(...renglones.flatMap(([t, l], i) => {
    const b = document.createElement("b"); b.textContent = t + ": ";
    return [...(i ? [document.createElement("br")] : []), b, document.createTextNode(l)];
  }));
  $("mq-t-maq").hidden = $("mq-maq").hidden = !renglones.length;
  $("maq-conveyor").hidden = !PESTANAS.some(puede) && !apartadosHornos().length;   // perfil sin nada del conveyor
  window.pintarMenuFocos?.();                                 // Groover 1, ... (focos.js). Los hornos van dentro del Conveyor.
  window.pintarMenuLogica?.();                                // copias por lógica (logica.js), junto a su máquina de focos
  window.pintarMenuResumen?.();                               // resumen del turno (resumen.js), la primera tarjeta
}
window.pintarMenu = pintarMenu;
function verMenu() {
  document.body.classList.add("en-menu");
  document.body.classList.remove("en-focos", "en-hornos", "en-logica", "en-resumen");
  $("maq-conveyor").href = hashDePestana("", true) || "#";
  pintarMenu();
  if (puede("ubicacion") && window.resumenUbicacion) window.resumenUbicacion();   // carritos y DJs al momento
  window.scrollTo(0, 0);
}
const SUB_CONVEYOR = $("maq-sub").textContent;
function entrarMaquina(tab, conHistoria) {
  if (window.esResumen?.(tab)) {                              // resumen del turno (resumen.js)
    if (!puede(tab)) { verMenu(); return; }
    document.body.classList.remove("en-menu", "en-hornos", "en-focos", "en-logica"); document.body.classList.add("en-resumen");
    const url = location.pathname + location.search + hashDePestana(tab, false);
    if (conHistoria) history.pushState({ desdeMenu: true }, "", url); else history.replaceState(history.state, "", url);
    window.mostrarResumen(); window.scrollTo(0, 0);
    return;
  }
  document.body.classList.remove("en-resumen");
  if (window.esLogica?.(tab)) {                               // máquina por lógica, copia sin focos (logica.js)
    if (!puede(tab)) { verMenu(); return; }
    document.body.classList.remove("en-menu", "en-hornos", "en-focos"); document.body.classList.add("en-logica");
    const url = location.pathname + location.search + hashDePestana(tab, false);
    if (conHistoria) history.pushState({ desdeMenu: true }, "", url); else history.replaceState(history.state, "", url);
    window.mostrarLogica(tab); window.scrollTo(0, 0);
    return;
  }
  document.body.classList.remove("en-logica");
  if (window.esFocos?.(tab)) {                                // máquina de focos (focos.js)
    if (!puede(tab)) { verMenu(); return; }
    document.body.classList.remove("en-menu", "en-hornos"); document.body.classList.add("en-focos");
    const url = location.pathname + location.search + hashDePestana(tab, false);
    if (conHistoria) history.pushState({ desdeMenu: true }, "", url); else history.replaceState(history.state, "", url);
    window.mostrarFocos(tab); window.scrollTo(0, 0);
    return;
  }
  if (window.esHornos?.(tab)) {                               // máquina de hornos (hornos.js); "gat" = la primera de su grupo
    tab = window.hornosDe(tab);
    if (!tab) { verMenu(); return; }
    document.body.classList.remove("en-menu", "en-focos"); document.body.classList.add("en-hornos");
    const url = location.pathname + location.search + hashDePestana(tab, false);
    if (conHistoria) history.pushState({ desdeMenu: true }, "", url); else history.replaceState(history.state, "", url);
    window.mostrarHornos(tab); window.marcarHornos(tab); window.scrollTo(0, 0);
    return;
  }
  const t = (tab === "mantenimiento" || tab === "phoenix" || tab === "reportes") && hayMantenimiento() ? tab
          : PESTANAS.includes(tab) && puede(tab) ? tab : PESTANAS.find(puede) || (hayMantenimiento() ? "mantenimiento" : null);
  if (!t) { verMenu(); return; }                              // el perfil no ve el conveyor
  document.body.classList.remove("en-menu", "en-focos", "en-hornos");
  $("maq-nombre").textContent = "Conveyor"; $("maq-sub").textContent = SUB_CONVEYOR;
  const url = location.pathname + location.search + hashDePestana(t, false);
  if (conHistoria) history.pushState({ desdeMenu: true }, "", url); else history.replaceState(history.state, "", url);
  mostrarPestana(t);
  for (const g of Object.values(graficas)) g.resize?.();       // las gráficas se dibujaron con el menú encima
  window.scrollTo(0, 0);
}
window.entrarMaquina = entrarMaquina;
$("maq-conveyor").onclick = (e) => { e.preventDefault(); entrarMaquina(pestana, true); };
$("btn-maq").onclick = () => {
  if (history.state?.desdeMenu) { history.back(); return; }     // así el botón "atrás" del navegador también funciona
  history.replaceState(null, "", location.pathname + location.search + hashDePestana("", true));
  verMenu();
};
window.addEventListener("popstate", () => {
  const t = pestanaDelHash();
  if (t) entrarMaquina(t, false); else verMenu();
});

// ------------------------------------------------------------------ arranque y refrescos
(async function inicio() {
  try { config = await pedir("/api/config"); } catch (e) { marcar("config", e); }
  $("pie").textContent = `Publicado desde ${config.equipo || location.hostname} · datos de la base conveyor`;
  leerUrl(config.costoHora);
  $("cmp-hasta").value = iso(new Date());
  $("cmp-costo").value = config.costoHora;
  if (config.umbralLargo) {
    const sel = $("largos-umbral");
    if (![...sel.options].some((o) => Number(o.value) === config.umbralLargo))
      sel.add(new Option(textoUmbral(config.umbralLargo), config.umbralLargo));
    sel.value = String(config.umbralLargo);
  }
  for (const m of config.maquinasFocos || []) NOMBRES_PEST[m.clave] = m.nombre;
  for (const m of config.maquinasLogica || []) NOMBRES_PEST[m.clave] = m.nombre;
  for (const m of config.maquinasHornos || []) NOMBRES_PEST[m.clave] = m.grupoClave ? `${m.grupo} · ${m.pestana}` : m.nombre;
  if (paginaSinAcceso()) return;                       // liga no válida o perfil sin pestañas
  iniciarTele();
  aplicarPestanas();
  const tablero = puede("tablero");
  await Promise.all([tablero ? cargarVivo() : null, tablero ? cargarDjs() : null, tablero ? cargarKpis() : null, cargarLinea()]);
  if (!tablero) marcar("config");                      // "Actualizado ..." aunque no haya Tablero
  const pedida = pestanaDelHash() || new URLSearchParams(location.search).get("tab");
  if (pedida) entrarMaquina(pedida, false);            // la dirección trae pestaña: directo a la máquina
  else { if (!tablero) mostrarPestana(PESTANAS.find(puede)); verMenu(); }

  setInterval(() => {                                   // cada 30 s: en vivo y DJs del día en curso
    cargarLinea();                                      // aunque la pestaña no se vea: así suena la alarma
    if (document.hidden || !puede("tablero")) return;
    cargarVivo();
    if (djsDia === null) cargarDjs();
  }, 30_000);
  setInterval(() => {                                   // cada 5 min: el periodo, si incluye hoy
    if (!document.hidden && puede("tablero") && filtro.hasta >= iso(new Date())) cargarKpis();
    if (!document.hidden && !$("tab-comparativo").hidden && $("cmp-hasta").value >= iso(new Date())) cargarComparativo();
    if (!document.hidden && (pestana === "paros" || pestana === "estaciones") && tele.hasta >= diaProduccionHoy()) cargarTele();
  }, 300_000);
})();
