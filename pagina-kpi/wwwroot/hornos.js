/* Máquinas de hornos (curado, secado, ...): tarjeta en el menú de máquinas y pestaña Quemadores.
   Solo pide datos a /api/hornos/<clave> (y /serie para la gráfica) y los dibuja. Va en su propio bloque
   (usa $, pedir, config, puede, diaCorto, css, rgba, esNum, nf1, n0, iso, sumarDias, hashDePestana de app.js). */
(() => {
"use strict";

const EST = {
  act: { t: "Activo",   cl: "st-run", txt: "gas principal abierto" },
  ina: { t: "Inactivo", cl: "st-uso", txt: "gas principal cerrado" },
  sin: { t: "Sin dato", cl: "st-sin", txt: "sin lectura vigente del PLC o colector sin latir" },
};
const ORDEN = ["act", "ina", "sin"];
const TURNOS = { 1: "07:00–16:30", 2: "16:30–01:00", 3: "01:00–07:00" };
const COLORES = ["--ho-c1", "--ho-c2", "--ho-c3", "--ho-c4", "--ho-c5", "--ho-c6"];

const maquinas = () => config.maquinasHornos || [];
// Grupos: varias máquinas en UN botón del menú (ej. GAT = Secado + Curado), cada una es una pestaña.
// Una máquina sin grupo es su propio botón. La clave del botón es la del grupo (gat) o la de la máquina.
const unidad = (m) => m.grupoClave || m.clave;
const miembros = (u) => maquinas().filter((m) => unidad(m) === u);
const unidades = () => [...new Set(maquinas().map(unidad))];
// "gas" = pestaña Gas del grupo (gas.js); solo existe si el servidor la manda en config.gas (compu de la página).
const esGas = (clave) => clave === "gas" && !!config.gas && maquinas().some((m) => unidad(m) === config.gas.grupo && puede(m.clave));
// "tend-<grupo>" = pestaña Tendencias del grupo (salud de los quemadores, hornos_tend.js): la ve quien ve alguna de sus máquinas.
const esTend = (clave) => String(clave).startsWith("tend-") && miembros(clave.slice(5)).some((m) => puede(m.clave));
window.esHornos = (clave) => esGas(clave) || esTend(clave) || maquinas().some((m) => m.clave === clave || unidad(m) === clave);
window.esGrupoHornos = (clave) => maquinas().some((m) => m.grupoClave && m.clave === clave);
window.grupoHornos = (clave) => { const m = maquinas().find((x) => x.clave === clave); return m?.grupoClave ? m.grupo : null; };
window.pestanaHornos = (clave) => { const m = maquinas().find((x) => x.clave === clave); return m?.grupoClave ? m.pestana : "Quemadores"; };
/** Máquina que se abre con esa clave (la del grupo = la primera pestaña que el perfil puede ver). */
window.hornosDe = (clave) => {
  if (esGas(clave)) return "gas";
  if (esTend(clave)) return clave;
  const m = maquinas().find((x) => x.clave === clave);
  if (m) return puede(m.clave) ? m.clave : (miembros(unidad(m)).find((x) => puede(x.clave))?.clave || null);
  return miembros(clave).find((x) => puede(x.clave))?.clave || null;
};

const el = (tag, clase, texto) => { const e = document.createElement(tag); if (clase) e.className = clase; if (texto != null) e.textContent = texto; return e; };
const hhmm = (ms) => new Date(ms).toLocaleTimeString("es-MX", { hour: "2-digit", minute: "2-digit", hour12: false });
const fmt = (seg) => {
  if (!esNum(seg)) return "–";
  const min = Math.round(seg / 60), h = Math.floor(min / 60), m = min % 60;
  if (h >= 48) return `${Math.floor(h / 24)} d ${h % 24} h`;
  return h ? (m ? `${h} h ${m} min` : `${h} h`) : `${m} min`;
};
const sinCero = (t) => t.replace(/[.,]0$/, "");
const pcv = (v) => (esNum(v) && isFinite(v) ? sinCero(nf1.format(v)) + " %" : "–");      // v ya viene en %
const pc = (x) => (esNum(x) && isFinite(x) ? pcv(x * 100) : "–");                        // fracción 0..1
const nf2 = new Intl.NumberFormat("es-MX", { minimumFractionDigits: 1, maximumFractionDigits: 2 });
const total = (seg) => ORDEN.reduce((s, k) => s + (seg?.[k] || 0), 0);
const sw = (k) => el("span", "sw " + EST[k].cl);
const colorSenal = (i) => css(COLORES[i % COLORES.length]);

/** Suma resúmenes de un quemador ({r:{seg,enc,actMaxSeg}, s:{clave:{prom,min,max,seg,bajo,alto}}}). */
function sumarQ(lista, senales) {
  const o = { r: { seg: { act: 0, ina: 0, sin: 0 }, enc: 0, actMaxSeg: 0 }, s: {} };
  for (const s of senales) o.s[s.clave] = { suma: 0, seg: 0, min: null, max: null, bajo: 0, alto: 0, prom: null };
  for (const x of lista) {
    if (!x) continue;
    for (const k of ORDEN) o.r.seg[k] += x.r?.seg?.[k] || 0;
    o.r.enc += x.r?.enc || 0; o.r.actMaxSeg = Math.max(o.r.actMaxSeg, x.r?.actMaxSeg || 0);
    for (const s of senales) {
      const a = x.s?.[s.clave], b = o.s[s.clave]; if (!a) continue;
      if (esNum(a.prom) && a.seg) { b.suma += a.prom * a.seg; b.seg += a.seg; }
      if (esNum(a.min)) b.min = b.min == null ? a.min : Math.min(b.min, a.min);
      if (esNum(a.max)) b.max = b.max == null ? a.max : Math.max(b.max, a.max);
      b.bajo += a.bajo || 0; b.alto += a.alto || 0;
    }
  }
  for (const s of senales) { const b = o.s[s.clave]; b.prom = b.seg ? b.suma / b.seg : null; }
  return o;
}

// ---------- estado de la pantalla
let maq = null;                 // clave de la máquina abierta
let modo = "hoy";               // hoy | turno | rango
let rango = null;               // { desde, hasta }
let datos = null;               // última respuesta
let ultimaCarga = 0;
const resumenes = {};           // clave -> respuesta de los últimos 7 días (para el menú y "Ahora")
let qSel = null, horasSel = 24, serie = null, graf = null, diaSel = null;
let enGas = false;              // se ve la pestaña Gas (gas.js) o Tendencias (hornos_tend.js) en lugar de los quemadores

async function cargar() {
  if (!maq || enGas) return;
  const q = modo === "rango" && rango ? `?desde=${rango.desde}&hasta=${rango.hasta}` : "";
  ultimaCarga = Date.now();
  try {
    const d = await pedir(`/api/hornos/${maq}${q}`);
    if (!q) { d._t = Date.now(); resumenes[maq] = d; }
    datos = d; $("ho-error").hidden = true;
    pintar();
  } catch (e) {
    $("ho-error").hidden = false; $("ho-error").textContent = "No se pudo leer la telemetría de los quemadores: " + e.message;
  }
}

function pintarColector(d) {
  const c = d.colector || {}, pill = $("ho-colector");
  const caido = c.caido !== false;
  pill.className = "pill " + (caido ? "mal" : c.estado === "OK" ? "ok" : "mal");
  pill.lastElementChild.textContent = !c.estado ? `Sin colector (máquina ${c.maquina ?? "?"})`
    : caido ? `Colector sin latir hace ${fmt(c.segundosSinLatido || 0)}` : `Colector ${c.estado}`;
  const dd = $("ho-datos"); dd.replaceChildren();
  const hasta = c.ultimoEnvio || d.ultimoDato;
  if (hasta) {
    const min = Math.max(0, Math.floor((d.ahora - hasta) / 60000));
    dd.append("Datos de telemetría hasta ", el("b", null, hhmm(hasta)), ` (último lote hace ${min < 1 ? "menos de 1 min" : fmt(min * 60)})`);
    dd.title = "El colector manda los datos por lotes: el estado de ahora puede ir unos minutos atrás.";
  }
}

/** Qué resumen de cada quemador se muestra según el modo: [{n, nombre, r, s}] y un título. */
function seleccion(d) {
  const dias = d.dias || [], senales = d.maquina.senales, hoy = dias.find((x) => x.dia === d.hoy) || dias[dias.length - 1];
  const nombres = (d.actual || []).map((a) => a.nombre);
  const lista = (fuente) => nombres.map((nombre, i) => ({ n: i + 1, nombre, ...sumarQ(fuente(i), senales) }));
  if (modo === "rango") {
    return { q: lista((i) => dias.map((x) => x.total[i])), nDias: dias.length,
             titulo: dias.length ? `Del ${diaCorto(dias[0].dia)} al ${diaCorto(dias[dias.length - 1].dia)} (${dias.length} día${dias.length === 1 ? "" : "s"})` : "Sin días" };
  }
  if (!hoy) return { q: lista(() => []), titulo: "" };
  const hasta = Math.min(d.hastaDatos ?? hoy.medidoHasta, hoy.fin);
  if (modo === "turno") {
    const lim = [[1, hoy.ini, hoy.t2], [2, hoy.t2, hoy.t3], [3, hoy.t3, hoy.fin]];
    const [n, a, b] = lim.find(([, a, b]) => d.ahora >= a && d.ahora < b) || lim[0];
    const t = hoy.turnos.find((x) => x.n === n);
    return { q: lista((i) => [t.q[i]]), titulo: `Turno ${n} (${TURNOS[n]}) · ${diaCorto(hoy.dia)}, de ${hhmm(a)} a ${hhmm(Math.min(hasta, b))}` };
  }
  return { q: lista((i) => [hoy.total[i]]), titulo: `Hoy, ${diaCorto(hoy.dia)}, de 07:00 a ${hhmm(hasta)}` };
}

function pintar() {
  if (!datos) return;
  const d = datos;
  $("ho-titulo").textContent = d.maquina.nombre;
  pintarColector(d);
  // tags que no están dados de alta
  const f = d.encontrados?.faltan || [];
  $("ho-faltan").hidden = !f.length;
  if (f.length) $("ho-faltan").textContent = `No están en telemetria.tags (máquina ${d.maquina.maquinaId}) o están inactivos, así que no se muestran: ` +
    (f.length > 12 ? f.slice(0, 12).join(", ") + ` y ${f.length - 12} más` : f.join(", ")) + ".";

  $("ho-periodo").textContent = modo === "rango" ? "Días de producción de 07:00 a 07:00 (máximo 31)"
                                                 : `Día de producción ${diaCorto(d.hoy)}, de 07:00 a 07:00 · en curso`;
  ["ho-desde", "ho-hasta", "ho-ver", "ho-7"].forEach((id) => ($(id).disabled = modo !== "rango"));
  if (modo !== "rango" || !rango) {
    const dias = d.dias || []; if (dias.length) { $("ho-desde").value = dias[0].dia; $("ho-hasta").value = dias[dias.length - 1].dia; }
  }
  $("ho-desde").max = $("ho-hasta").max = d.hoy;

  pintarAhora(resumenes[maq]?.dias ? resumenes[maq] : d);       // el estado de ahora, aunque se vea un rango pasado
  const S = seleccion(d);
  $("ho-res-nota").textContent = S.titulo + " · válvula y llama: promedio por tiempo SOLO con el quemador activo";
  pintarTabla(d, S);
  pintarGantt(d);
  pintarCalor(d);
  pintarBotonesQ(d);
  if (!serie || serie._maq !== maq) cargarSerie();
}

// ---------- ahora: un recuadro por quemador
function pintarAhora(d) {
  const A = $("ho-ahora"); A.replaceChildren();
  const senales = d.maquina.senales, act = d.actual || [];
  const hoy = (d.dias || []).find((x) => x.dia === d.hoy);
  const cuenta = { act: 0, ina: 0, sin: 0 };
  for (const a of act) cuenta[a.estado] = (cuenta[a.estado] || 0) + 1;
  // tarjetas de arriba
  const T = $("ho-tiles"); T.replaceChildren();
  const tile = (lab, valor, sub, k) => {
    const t = el("div", "tile"), l = el("span", "t-label"); if (k) l.append(sw(k)); l.append(lab);
    t.append(l, el("span", "t-valor", valor), el("span", "t-sub", sub)); T.append(t);
  };
  const encHoy = hoy ? hoy.total.reduce((s, x) => s + (x.r.enc || 0), 0) : null;
  const actHoy = hoy ? hoy.total.reduce((s, x) => s + (x.r.seg.act || 0), 0) : null;
  tile("Activos ahora", `${cuenta.act} de ${act.length}`, "con el gas principal abierto", "act");
  tile("Inactivos", n0(cuenta.ina), "gas principal cerrado", "ina");
  tile("Sin dato", n0(cuenta.sin), cuenta.sin ? "sin lectura vigente del PLC" : "todos con dato", "sin");
  tile("Encendidos hoy", n0(encHoy), "veces que un quemador pasó de inactivo a activo");
  tile("Horas-quemador hoy", fmt(actHoy), "suma del tiempo activo de todos los quemadores");

  for (const a of act) {
    const c = el("div", "ho-q e-" + a.estado + (qSel === a.n ? " sel" : ""));
    c.tabIndex = 0; c.setAttribute("role", "button"); c.title = "Ver la gráfica de este quemador";
    const cab = el("div", "ho-q-cab"), pill = el("span", "pill");
    pill.append(el("span", "d " + EST[a.estado].cl), el("span", null, EST[a.estado].t));
    cab.append(el("b", null, a.nombre), pill);
    c.append(cab);
    const desde = !a.tieneActivo ? "sin tag de activo"
      : a.desde == null ? "" : a.desdeAntes ? `desde antes de las ${hhmm(a.desde)}` : `desde las ${hhmm(a.desde)} (${fmt((a.hasta - a.desde) / 1000)})`;
    c.append(el("p", "nota ho-desde", desde));
    let alerta = false;
    senales.forEach((s, i) => {
      const v = a.senales?.[s.clave];
      const fila = el("div", "ho-med"), lab = el("span", "lab", s.nombre), val = el("span", "val"), sub = el("span", "sub");
      const barra = el("div", "ho-barra"), b = el("i"); barra.append(b);
      b.style.background = colorSenal(i);
      if (v === null || v === undefined) { val.textContent = "–"; sub.textContent = "no dada de alta"; fila.classList.add("nd"); }
      else if (v.sinDato) { val.textContent = "–"; sub.textContent = "sin dato"; fila.classList.add("nd"); }
      else if (s.tipo === "bool") { val.textContent = v.crudo >= 0.5 ? "Sí" : "No"; b.style.width = v.crudo >= 0.5 ? "100%" : "0"; }
      else {
        val.textContent = pcv(v.pct); b.style.width = Math.max(0, Math.min(100, v.pct)) + "%";
        sub.textContent = `${nf2.format(v.valor)} ${s.unidad || ""}`.trim();
        sub.title = `Valor del PLC: ${n0(v.crudo)} · leído a las ${hhmm(v.ms)}`;
        const fuera = a.estado === "act" && ((esNum(s.bajo) && v.pct < s.bajo) || (esNum(s.alto) && v.pct > s.alto));
        if (fuera) { fila.classList.add("alerta"); alerta = true; sub.textContent += esNum(s.bajo) && v.pct < s.bajo ? " · baja" : " · alta"; }
      }
      fila.append(lab, val, barra, sub); c.append(fila);
    });
    if (alerta) c.classList.add("alerta");
    const r = hoy?.total[a.n - 1];
    if (r) c.append(el("p", "nota ho-hoy", `Hoy: activo ${fmt(r.r.seg.act)} · ${r.r.enc} encendido${r.r.enc === 1 ? "" : "s"}`));
    const abrir = () => { qSel = a.n; cargarSerie(); $("ho-graf-caja").scrollIntoView({ behavior: "smooth", block: "start" }); };
    c.onclick = abrir; c.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); abrir(); } };
    A.append(c);
  }
  if (!act.length) A.append(el("p", "nota", "Todavía no hay datos de esta máquina."));
}

// ---------- tabla resumen por quemador
function pintarTabla(d, S) {
  const senales = d.maquina.senales, t = $("ho-tabla"); t.replaceChildren();
  const ahora = resumenes[maq]?.actual || d.actual || [];
  const th = el("thead"), tr = el("tr");
  const cols = ["Quemador", "Ahora", "Activo", "% activo", "Inactivo", "Sin dato", "Encendidos"];
  for (const s of senales) cols.push(s.tipo === "bool" ? `${s.nombre} (% en 1)` : `${s.nombre} prom.`, ...(s.tipo === "bool" ? [] : [`${s.nombre} mín – máx`]));
  for (const s of senales) if (esNum(s.bajo) || esNum(s.alto)) cols.push(`${s.nombre} fuera de rango`);
  cols.forEach((h, i) => { const c = el("th", i ? "num" : null, h); tr.append(c); });
  th.append(tr);
  const tb = el("tbody");
  const filaDe = (nombre, estado, x) => {
    const r = el("tr"), T = total(x.r.seg);
    const celda = (txt, clase) => r.append(el("td", clase, txt));
    celda(nombre);
    if (estado) { const c = el("td", "num"); const p = el("span", "pill"); p.append(el("span", "d " + EST[estado].cl), el("span", null, EST[estado].t)); c.append(p); r.append(c); }
    else celda("", "num");
    celda(fmt(x.r.seg.act), "num"); celda(T ? pc(x.r.seg.act / T) : "–", "num"); celda(fmt(x.r.seg.ina), "num");
    celda(x.r.seg.sin ? fmt(x.r.seg.sin) : "–", "num"); celda(n0(x.r.enc), "num");
    for (const s of senales) {
      const v = x.s[s.clave];
      celda(pcv(v.prom), "num");
      if (s.tipo !== "bool") celda(esNum(v.min) ? `${pcv(v.min)} – ${pcv(v.max)}` : "–", "num");
    }
    for (const s of senales) if (esNum(s.bajo) || esNum(s.alto)) { const v = x.s[s.clave], f = (v.bajo || 0) + (v.alto || 0); celda(f ? fmt(f) : "–", "num" + (f ? " alerta" : "")); }
    tb.append(r);
  };
  S.q.forEach((x, i) => filaDe(x.nombre, ahora[i]?.estado, x));
  if (S.q.length > 1) {
    const todos = sumarQ(S.q, senales); todos.r.actMaxSeg = 0;
    const tf = el("tfoot"); const sav = tb; filaDe("Todos", null, todos);
    tf.append(sav.lastElementChild); t.append(th, tb, tf);
  } else t.append(th, tb);
}

// ---------- línea de tiempo de un día: un renglón por quemador
function pintarGantt(d) {
  const sel = $("ho-dia"), lineas = d.lineas || [];
  if (!lineas.some((L) => L.dia === diaSel)) diaSel = lineas[0]?.dia || null;
  sel.replaceChildren(...lineas.map((L) => new Option(L.dia === d.hoy ? `${diaCorto(L.dia)} (hoy)` : diaCorto(L.dia), L.dia)));
  sel.value = diaSel || "";
  const G = $("ho-gantt"); G.replaceChildren();
  const L = lineas.find((x) => x.dia === diaSel);
  if (!L) { G.append(el("p", "nota", "Sin datos")); return; }
  const hasta = d.hastaDatos ?? d.ahora, largo = L.fin - L.ini;
  (d.actual || []).forEach((a, i) => {
    const fila = el("div", "fila"), pista = el("div", "pista");
    fila.append(el("span", "nota", a.nombre));
    for (const [x, y, k] of L.q[i] || []) {
      const s = el("div", "seg " + EST[k].cl);
      s.style.left = (100 * (x - L.ini)) / largo + "%"; s.style.width = (100 * (y - x)) / largo + "%";
      s.title = `${a.nombre} · ${EST[k].t} · ${hhmm(x)}–${hhmm(y)} (${fmt((y - x) / 1000)})`;
      pista.append(s);
    }
    if (hasta < L.fin) { const f = el("div", "futuro"); f.style.left = (100 * (Math.max(hasta, L.ini) - L.ini)) / largo + "%"; pista.append(f); }
    fila.append(pista); G.append(fila);
  });
  const eje = el("div", "eje"), marcas = el("div");
  ["07:00", "09:00", "11:00", "13:00", "15:00", "17:00", "19:00", "21:00", "23:00", "01:00", "03:00", "05:00", "07:00"].forEach((x) => marcas.append(el("span", null, x)));
  eje.append(el("span"), marcas); G.append(eje);
  const ley = $("ho-ley"); ley.replaceChildren();
  for (const k of ORDEN) { const s = el("span"); s.append(sw(k), `${EST[k].t} (${EST[k].txt})`); ley.append(s); }
  const s = el("span"), f = el("span", "sw fut"); s.append(f, "aún no pasa / aún no llega"); ley.append(s);
}
$("ho-dia").onchange = () => { diaSel = $("ho-dia").value; pintarGantt(datos); };

// ---------- histórico por día: quemador x día, la medida que se escoja
function medidas(d) {
  const l = [
    { k: "horas", t: "Horas activo", f: (x) => x.r.seg.act, txt: (v) => (v ? sinCero(nf1.format(v / 3600)) : "0"), escala: () => 86400, color: "--st-run" },
    { k: "pct", t: "% activo (del tiempo medido)", f: (x) => { const T = total(x.r.seg); return T ? (100 * x.r.seg.act) / T : null; }, txt: (v) => pcv(v), escala: () => 100, color: "--st-run" },
    { k: "enc", t: "Encendidos", f: (x) => x.r.enc, txt: (v) => n0(v), escala: (max) => Math.max(1, max), color: "--ho-c3" },
  ];
  d.maquina.senales.forEach((s, i) => {
    l.push({ k: "p-" + s.clave, t: `${s.nombre}: promedio con el quemador activo`, f: (x) => x.s[s.clave]?.prom, txt: pcv, escala: () => 100, color: COLORES[i % COLORES.length] });
    if (s.tipo !== "bool")
      l.push({ k: "m-" + s.clave, t: `${s.nombre}: mínimo con el quemador activo`, f: (x) => x.s[s.clave]?.min, txt: pcv, escala: () => 100, color: COLORES[i % COLORES.length] });
  });
  return l;
}
function pintarCalor(d) {
  const sel = $("ho-met"), M = medidas(d), antes = sel.value;
  sel.replaceChildren(...M.map((m) => new Option(m.t, m.k)));
  sel.value = M.some((m) => m.k === antes) ? antes : "horas";
  const m = M.find((x) => x.k === sel.value), dias = d.dias || [], t = $("ho-calor"); t.replaceChildren();
  const th = el("thead"), tr = el("tr"); tr.append(el("th", null, "Quemador"));
  for (const x of dias) { const c = el("th", "num", x.dia.slice(8, 10) + "/" + x.dia.slice(5, 7)); c.title = diaCorto(x.dia) + (x.dia === d.hoy ? " (hoy, hasta el último dato)" : ""); tr.append(c); }
  th.append(tr);
  const vals = (d.actual || []).map((a, i) => dias.map((x) => { const v = m.f(x.total[i]); return esNum(v) ? Number(v) : null; }));
  const max = Math.max(0, ...vals.flat().filter((v) => v != null)), esc = m.escala(max), color = css(m.color);
  const tb = el("tbody");
  (d.actual || []).forEach((a, i) => {
    const r = el("tr"); r.append(el("td", null, a.nombre));
    vals[i].forEach((v, j) => {
      const c = el("td", "num ho-celda", v == null ? "–" : m.txt(v));
      if (v != null) c.style.background = rgba(color, Math.min(0.85, 0.08 + (0.77 * v) / esc));
      if (v != null && v / esc > 0.6) c.classList.add("fuerte");
      c.title = `${a.nombre} · ${diaCorto(dias[j].dia)} · ${m.t}: ${v == null ? "sin dato" : m.txt(v)}`;
      r.append(c);
    });
    tb.append(r);
  });
  t.append(th, tb);
}
$("ho-met").onchange = () => pintarCalor(datos);

// ---------- gráfica de un quemador
function pintarBotonesQ(d) {
  const B = $("ho-qs"); B.replaceChildren();
  const act = resumenes[maq]?.actual || d.actual || [];
  if (qSel == null || qSel > act.length) qSel = (act.find((a) => a.estado === "act") || act[0])?.n ?? 1;
  for (const a of act) {
    const b = el("button", "btn-sec" + (a.n === qSel ? " on" : ""), a.nombre.replace(/^Quemador\s*/i, "Q"));
    b.type = "button"; b.title = a.nombre; b.setAttribute("aria-pressed", String(a.n === qSel));
    b.onclick = () => { qSel = a.n; cargarSerie(); };
    B.append(b);
  }
}
async function cargarSerie() {
  if (!maq || !qSel || enGas) return;
  const pedidoMaq = maq, q = qSel, h = horasSel;
  document.querySelectorAll("#ho-qs button").forEach((b, i) => { b.classList.toggle("on", i + 1 === q); b.setAttribute("aria-pressed", String(i + 1 === q)); });
  document.querySelectorAll("#ho-ahora .ho-q").forEach((c, i) => c.classList.toggle("sel", i + 1 === q));
  document.querySelectorAll("#ho-rangos button").forEach((b) => b.classList.toggle("on", +b.dataset.h === h));
  $("ho-graf-tit").textContent = `${(datos?.actual || [])[q - 1]?.nombre || "Quemador " + q}: señales en el tiempo`;
  try {
    const s = await pedir(`/api/hornos/${pedidoMaq}/serie?q=${q}&horas=${h}`);
    if (pedidoMaq !== maq || q !== qSel || h !== horasSel) return;           // ya se pidió otra
    s._maq = pedidoMaq; serie = s; $("ho-graf-error").hidden = true;
    pintarSerie();
  } catch (e) {
    $("ho-graf-error").hidden = false; $("ho-graf-error").textContent = "No se pudo leer la gráfica: " + e.message;
  }
}
function pintarSerie() {
  if (!serie) return;
  const s = serie, pts = s.puntos || [];
  const hayDatos = pts.some((p) => p.slice(1).some((v) => v != null));
  $("ho-graf-sub").textContent = (hayDatos ? `Cada punto = promedio de ${s.seg >= 60 ? s.seg / 60 + " min" : s.seg + " s"} · ` : "Sin lecturas en este rango · ")
    + "fondo verde = quemador activo · las señales van en % de su rango (4–20 mA = 0–100 %)";
  if (graf) { graf.destroy(); graf = null; }
  if (!pts.length) return;
  const t2 = css("--texto-2"), rej = css("--rejilla"), horas = s.horas;
  const ds = [];
  s.senales.forEach((x, i) => {
    if (!x.encontrada) return;
    const c = colorSenal(i);
    ds.push({ label: x.nombre, data: pts.map((p) => ({ x: p[0], y: p[2 + 3 * i] })), _i: i, borderColor: c, backgroundColor: c,
              borderWidth: 2, pointRadius: 0, pointHoverRadius: 4, spanGaps: false, stepped: x.tipo === "bool", order: 1 });
  });
  if (s.tieneActivo)
    ds.push({ label: "Activo", data: pts.map((p) => ({ x: p[0], y: p[1] == null ? null : p[1] * 100 })), _act: true,
              borderWidth: 0, pointRadius: 0, pointHoverRadius: 0, fill: "origin", stepped: "middle", spanGaps: false,
              backgroundColor: rgba(css("--st-run"), 0.14), borderColor: "transparent", order: 9 });
  const fecha = (ms) => new Date(ms).toLocaleString("es-MX", { weekday: "short", day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false });
  graf = new Chart($("ho-graf"), {
    type: "line",
    data: { datasets: ds },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, parsing: false, normalized: true,
      interaction: { mode: "index", intersect: false },
      scales: {
        x: { type: "linear", min: pts[0][0], max: pts[pts.length - 1][0], grid: { display: false }, border: { color: rej },
             afterBuildTicks: (ax) => {
               const paso = (horas === 8 ? 1 : horas === 24 ? 2 : 24) * 3600e3, t = [], f = new Date(ax.min);
               f.setMinutes(0, 0, 0); if (horas > 24) f.setHours(0);
               for (let v = f.getTime(); v <= ax.max; v += paso) if (v >= ax.min) t.push({ value: v });
               ax.ticks = t; },
             ticks: { color: t2, autoSkip: false, maxRotation: 0,
                      callback: (v) => horas > 24 ? new Date(v).toLocaleDateString("es-MX", { weekday: "short", day: "2-digit" }) : hhmm(v) } },
        y: { min: 0, max: 100, grid: { color: rej }, border: { display: false },
             title: { display: true, text: "% del rango", color: t2 }, ticks: { color: t2, stepSize: 20, callback: (v) => v + " %" } },
      },
      plugins: {
        legend: { position: "top", align: "end", labels: { color: t2, boxWidth: 12, boxHeight: 12 } },
        tooltip: { backgroundColor: css("--superficie"), titleColor: css("--texto"), bodyColor: t2,
          borderColor: rej, borderWidth: 1, padding: 10,
          callbacks: {
            title: (it) => fecha(it[0].parsed.x),
            label: (c) => {
              const ds = c.dataset, p = pts[c.dataIndex];
              if (ds._act) return ` Activo: ${p[1] == null ? "sin dato" : pc(p[1]) + " del intervalo"}`;
              const v = p[2 + 3 * ds._i];
              if (v == null) return ` ${ds.label}: sin dato`;
              if (s.senales[ds._i].tipo === "bool") return ` ${ds.label}: ${pcv(v)} del intervalo en 1`;
              const mn = p[3 + 3 * ds._i], mx = p[4 + 3 * ds._i];
              return ` ${ds.label}: ${pcv(v)}` + (mn !== mx ? ` (mín ${pcv(mn)} · máx ${pcv(mx)})` : "");
            } } },
      },
    },
  });
}
document.querySelectorAll("#ho-rangos button").forEach((b) => (b.onclick = () => { horasSel = +b.dataset.h; cargarSerie(); }));

// ---------- temperatura por zona (PV y SP de cada lazo PID)
const ZCOL = [...COLORES, "--ho-c7"];
const colorZona = (i) => css(ZCOL[i % ZCOL.length]);
let temp = null, tGraf = null, zSel = null, tHoras = 24;
const grados = (v, u) => (esNum(v) ? nf1.format(v) + (u ?? "°") : "–");
const conSigno = (v, u) => (esNum(v) ? (v > 0 ? "+" : v < 0 ? "−" : "±") + nf1.format(Math.abs(v)) + (u ?? "°") : "–");

async function cargarTemp() {
  const m = maquinas().find((x) => x.clave === maq), bloque = $("ho-temp-bloque");
  if (!m || !(m.zonas > 0) || enGas) { bloque.hidden = true; return; }
  bloque.hidden = false;
  const k = maq, h = tHoras;
  document.querySelectorAll("#ho-trangos button").forEach((b) => b.classList.toggle("on", +b.dataset.h === h));
  try {
    const d = await pedir(`/api/hornos/${k}/temperaturas?horas=${h}`);
    if (k !== maq || h !== tHoras) return;                        // ya se pidió otra
    temp = d; $("ho-temp-error").hidden = true;
    pintarTemp();
  } catch (e) {
    $("ho-temp-error").hidden = false; $("ho-temp-error").textContent = "No se pudo leer la temperatura de las zonas: " + e.message;
  }
}
// Promedio del horno: zonas con dato vigente y su quemador activo (zona n = quemador n). Todas pesan igual.
const zonaApagada = (n) => (resumenes[maq]?.actual || datos?.actual || [])[n - 1]?.estado === "ina";
function promedioAhora(d) {
  const conPV = d.zonas.filter((z) => z.encontradaPV && esNum(z.pv?.valor));
  const entran = conPV.filter((z) => !zonaApagada(z.n));
  const media = (xs) => (xs.length ? xs.reduce((a, b) => a + b, 0) / xs.length : null);
  const sps = d.zonas.map((z) => z.sp?.valor).filter(esNum);
  const spIgual = sps.length > 0 && Math.max(...sps) - Math.min(...sps) <= 0.5;
  const spE = entran.map((z) => z.sp?.valor).filter(esNum);
  const ord = [...entran].sort((a, b) => a.pv.valor - b.pv.valor);
  return { entran, fuera: d.zonas.filter((z) => !entran.includes(z)), pv: media(entran.map((z) => z.pv.valor)),
           sp: spIgual ? sps[0] : media(spE.length ? spE : sps), spIgual, spMin: sps.length ? Math.min(...sps) : null, spMax: sps.length ? Math.max(...sps) : null,
           fria: ord[0], caliente: ord[ord.length - 1], todas: media(conPV.map((z) => z.pv.valor)), ms: entran.length ? Math.max(...entran.map((z) => z.pv.ms)) : null };
}
/** Por punto de la gráfica: promedio de la medida de las zonas activas en esa cubeta y el set point del horno. */
function promedioSerie(d) {
  const pts = d.puntos || [], A = d.activos || [];
  return pts.map((p, k) => {
    let s = 0, n = 0, ss = 0, ns = 0;
    d.zonas.forEach((z, i) => {
      const pv = p[1 + 2 * i], sp = p[2 + 2 * i];
      if (esNum(sp)) { ss += sp; ns++; }
      if (esNum(pv) && A[k]?.[i] !== 0) { s += pv; n++; }     // 0 = quemador apagado en esa cubeta; null = no se sabe (cuenta)
    });
    return { x: p[0], pv: n ? s / n : null, sp: ns ? ss / ns : null, n };
  });
}
const nombreArea = () => { const m = maquinas().find((x) => x.clave === maq); return m?.pestana || m?.nombre || "horno"; };

function pintarTemp() {
  if (!temp) return;
  const d = temp, u = d.unidad || "°", tol = d.tolerancia;
  // recuadros
  const G = $("ho-zonas"); G.replaceChildren();
  const P = promedioAhora(d);
  {
    const c = el("button", "ho-z ho-zprom"); c.type = "button";
    const cab = el("div", "ho-z-cab"); cab.append(el("b", null, "Promedio del horno"), el("span", null, P.ms ? "ahora · " + hhmm(P.ms) : "ahora"));
    if (!esNum(P.pv)) { c.classList.add("nd"); c.append(cab, el("div", "ho-z-pv", "sin zonas activas"), el("div", "ho-z-sp", "ninguna zona con dato y su quemador activo")); }
    else {
      const dif = esNum(P.sp) ? P.pv - P.sp : null;
      if (esNum(dif) && esNum(tol) && Math.abs(dif) > tol) c.classList.add("alerta");
      const l2 = el("div", "ho-z-sp");
      if (esNum(P.sp)) l2.append(`${P.spIgual ? "Set point" : "SP promedio"} ${grados(P.sp, u)} · `, el("span", "ho-z-dif", conSigno(dif, u)));
      else l2.textContent = "sin set point";
      const nn = P.entran.length, fuera = P.fuera.map((z) => "Z" + z.n);
      const det = el("div", "ho-zprom-det");
      det.innerHTML = `Promedio de <b>${nn} zona${nn === 1 ? "" : "s"}</b> con su quemador activo${fuera.length ? ` · no entran ${fuera.join(", ")} (apagadas o sin dato)` : ""}.` +
        (nn > 1 ? `<br>Más fría <b>Z${P.fria.n} ${grados(P.fria.pv.valor, u)}</b> · más caliente <b>Z${P.caliente.n} ${grados(P.caliente.pv.valor, u)}</b> · diferencia ${grados(P.caliente.pv.valor - P.fria.pv.valor, u)}` : "") +
        (esNum(P.todas) && Math.abs(P.todas - P.pv) >= 0.05 ? ` · con todas las zonas con dato: ${grados(P.todas, u)}` : "") +
        (!P.spIgual && esNum(P.spMin) ? `<br><span class="ho-zprom-ojo">Ojo: los set points de las zonas no son iguales (${grados(P.spMin, u)} a ${grados(P.spMax, u)}).</span>` : "");
      c.append(cab, el("div", "ho-z-pv", grados(P.pv, u)), l2, det);
      c.title = `Promedio de la medida (PV) de las zonas con su quemador activo${esNum(P.sp) ? `, contra el set point ${grados(P.sp, u)}` : ""}`;
    }
    if (zSel === "p") c.classList.add("sel");
    c.onclick = () => { zSel = zSel === "p" ? null : "p"; pintarTemp(); };
    G.append(c);
  }
  d.zonas.forEach((z, i) => {
    const c = el("button", "ho-z"); c.type = "button"; c.style.borderTopColor = colorZona(i);
    const cab = el("div", "ho-z-cab"); cab.append(el("b", null, z.nombre));
    const pv = z.pv?.valor, sp = z.sp?.valor;
    if (!P.entran.includes(z)) { const t = el("span", "ho-z-noentra", "no entra"); t.title = "No entra al promedio del horno (quemador apagado o sin dato)"; cab.firstChild.after(t); }
    if (!z.encontradaPV) { c.classList.add("nd"); c.append(cab, el("div", "ho-z-pv", "no dada de alta"), el("div", "ho-z-sp", "falta el tag en telemetria.tags")); }
    else if (!esNum(pv)) { c.classList.add("nd"); c.append(cab, el("div", "ho-z-pv", "sin dato vigente"), el("div", "ho-z-sp", esNum(sp) ? `SP ${grados(sp, u)}` : "")); }
    else {
      cab.append(el("span", null, hhmm(z.pv.ms)));
      const dif = esNum(sp) ? pv - sp : null;
      const apagado = (resumenes[maq]?.actual || datos?.actual || [])[z.n - 1]?.estado === "ina";   // zona n = quemador n
      if (apagado) c.classList.add("off");
      else if (esNum(dif) && esNum(tol) && Math.abs(dif) > tol) c.classList.add("alerta");
      const l2 = el("div", "ho-z-sp");
      if (esNum(sp)) l2.append(`SP ${grados(sp, u)} · `, el("span", "ho-z-dif", conSigno(dif, u)));
      else l2.textContent = z.encontradaSP ? "SP sin dato vigente" : "SP no dado de alta";
      c.append(cab, el("div", "ho-z-pv", grados(pv, u)), l2);
      if (apagado) c.append(el("div", "ho-z-off", "quemador apagado · no se marca"));
      c.title = `${z.nombre}: medida ${grados(pv, u)}` + (esNum(sp) ? `, set point ${grados(sp, u)} (${conSigno(dif, u)}; tolerancia ±${tol}${u})` : "");
    }
    if (zSel === z.n) c.classList.add("sel");
    c.onclick = () => { zSel = zSel === z.n ? null : z.n; pintarTemp(); };
    G.append(c);
  });
  // avisos de tags que faltan
  const faltan = d.zonas.flatMap((z) => [z.encontradaPV ? null : z.tagPV, z.encontradaSP ? null : z.tagSP]).filter(Boolean);
  const nota = $("ho-temp-nota");
  nota.textContent = `Temperatura medida (PV) y set point (SP) de cada zona · en rojo si se separa del set point más de ±${tol}${u} con su quemador activo (zona n = quemador n) · clic en una zona para ver su gráfica`
    + (faltan.length ? ` · No están en telemetria.tags: ${faltan.join(", ")}` : "");
  // botones de zona
  const B = $("ho-zsel"); B.replaceChildren();
  [{ n: null, t: "Todas" }, { n: "p", t: "Promedio", nombre: "Promedio del horno contra su set point" }, ...d.zonas.map((z) => ({ n: z.n, t: "Z" + z.n, nombre: z.nombre }))].forEach((x) => {
    const b = el("button", "btn-sec" + (x.n === zSel ? " on" : ""), x.t); b.type = "button";
    b.setAttribute("aria-pressed", String(x.n === zSel)); if (x.nombre) b.title = x.nombre;
    b.onclick = () => { zSel = x.n; pintarTemp(); };
    B.append(b);
  });
  pintarTGraf();
}
function pintarTGraf() {
  const d = temp, pts = d.puntos || [], u = d.unidad || "°";
  if (tGraf) { tGraf.destroy(); tGraf = null; }
  const prom = zSel === "p";
  const z = zSel && !prom ? d.zonas.find((x) => x.n === zSel) : null;
  $("ho-tgraf-tit").textContent = z ? `${z.nombre}: medida y set point` : prom ? "Promedio del horno: medida y set point" : "Temperatura en el tiempo";
  const hay = pts.some((p) => p.slice(1).some((v) => v != null));
  $("ho-tgraf-sub").textContent = (hay ? `Cada punto = promedio de ${d.seg >= 60 ? d.seg / 60 + " min" : d.seg + " s"}` : "Sin lecturas en este rango")
    + (z ? ` · línea punteada = set point · banda = ±${d.tolerancia}${u}`
       : prom ? ` · promedio de las zonas con su quemador activo · línea punteada = set point · banda = ±${d.tolerancia}${u}`
       : " · línea negra = promedio de las zonas con su quemador activo · punteada = set point del horno · clic en una zona para ver la suya");
  if (!pts.length) return;
  const t2 = css("--texto-2"), rej = css("--rejilla"), horas = d.horas, ds = [];
  const idx = (zz) => d.zonas.indexOf(zz);
  const S = promedioSerie(d), cProm = css("--texto"), area = nombreArea();
  const spDs = (o) => ({ label: `Set point (${area})`, data: S.map((q) => ({ x: q.x, y: q.sp })), borderColor: t2, backgroundColor: t2, borderDash: [7, 4], borderWidth: 2.2, pointRadius: 0, pointHoverRadius: 3, stepped: true, spanGaps: false, _prom: 1, order: o });
  if (prom) {
    const tol = d.tolerancia;
    ds.push({ label: "Promedio medido (PV)", data: S.map((q) => ({ x: q.x, y: q.pv })), borderColor: cProm, backgroundColor: cProm, borderWidth: 2.5, pointRadius: 0, pointHoverRadius: 4, spanGaps: false, _prom: 1, order: 1 });
    ds.push(spDs(2));
    if (esNum(tol)) {
      ds.push({ label: "_alto", data: S.map((q) => ({ x: q.x, y: q.sp == null ? null : q.sp + tol })), borderWidth: 0, pointRadius: 0, pointHoverRadius: 0, stepped: true, fill: "+1", backgroundColor: rgba(css("--texto-3"), 0.10), _banda: true, order: 9 });
      ds.push({ label: "_bajo", data: S.map((q) => ({ x: q.x, y: q.sp == null ? null : q.sp - tol })), borderWidth: 0, pointRadius: 0, pointHoverRadius: 0, stepped: true, _banda: true, order: 9 });
    }
  } else if (z) {
    const i = idx(z), c = colorZona(i), tol = d.tolerancia;
    ds.push({ label: "Medida (PV)", data: pts.map((p) => ({ x: p[0], y: p[1 + 2 * i] })), borderColor: c, backgroundColor: c, borderWidth: 2, pointRadius: 0, pointHoverRadius: 4, spanGaps: false, order: 1 });
    ds.push({ label: "Set point (SP)", data: pts.map((p) => ({ x: p[0], y: p[2 + 2 * i] })), borderColor: t2, backgroundColor: t2, borderDash: [6, 4], borderWidth: 1.6, pointRadius: 0, pointHoverRadius: 3, stepped: true, spanGaps: false, order: 2 });
    if (esNum(tol)) {
      ds.push({ label: "_alto", data: pts.map((p) => ({ x: p[0], y: p[2 + 2 * i] == null ? null : p[2 + 2 * i] + tol })), borderWidth: 0, pointRadius: 0, pointHoverRadius: 0, stepped: true, fill: "+1", backgroundColor: rgba(css("--texto-3"), 0.10), _banda: true, order: 9 });
      ds.push({ label: "_bajo", data: pts.map((p) => ({ x: p[0], y: p[2 + 2 * i] == null ? null : p[2 + 2 * i] - tol })), borderWidth: 0, pointRadius: 0, pointHoverRadius: 0, stepped: true, _banda: true, order: 9 });
    }
  } else d.zonas.forEach((zz, i) => {
    if (!zz.encontradaPV) return;
    const c = colorZona(i);
    ds.push({ label: zz.nombre, data: pts.map((p) => ({ x: p[0], y: p[1 + 2 * i] })), borderColor: c, backgroundColor: c, borderWidth: 2, pointRadius: 0, pointHoverRadius: 4, spanGaps: false, _i: i, order: 3 });
  });
  if (!z && !prom) {
    ds.push({ label: "Promedio (zonas activas)", data: S.map((q) => ({ x: q.x, y: q.pv })), borderColor: cProm, backgroundColor: cProm, borderWidth: 3.5, pointRadius: 0, pointHoverRadius: 4, spanGaps: false, _prom: 1, order: 0 });
    ds.push(spDs(1));
  }
  const fecha = (ms) => new Date(ms).toLocaleString("es-MX", { weekday: "short", day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false });
  // Etiqueta del set point de AHORA en el eje izquierdo (el último set point con dato del rango)
  const ultSP = (serie) => { for (let k = serie.length - 1; k >= 0; k--) if (esNum(serie[k])) return serie[k]; return null; };
  const spAhora = z ? ultSP(pts.map((p) => p[2 + 2 * idx(z)])) : ultSP(S.map((q) => q.sp));
  const etiquetaSP = {
    id: "etiquetaSP",
    afterDraw(ch) {
      const y = ch.scales.y, a = ch.chartArea; if (!esNum(spAhora) || !y || spAhora < y.min || spAhora > y.max) return;
      const py = y.getPixelForValue(spAhora), c = ch.ctx, txt = "SP " + grados(spAhora, u);
      c.save();
      c.font = `600 11.5px ${getComputedStyle(document.body).fontFamily}`;
      const w = c.measureText(txt).width + 12, h = 19, x1 = a.left - 6, x0 = x1 - w;
      c.fillStyle = css("--texto-2");
      c.beginPath();
      c.moveTo(x0 + 4, py - h / 2); c.lineTo(x1, py - h / 2); c.lineTo(x1 + 6, py); c.lineTo(x1, py + h / 2); c.lineTo(x0 + 4, py + h / 2);
      c.quadraticCurveTo(x0, py + h / 2, x0, py + h / 2 - 4); c.lineTo(x0, py - h / 2 + 4); c.quadraticCurveTo(x0, py - h / 2, x0 + 4, py - h / 2);
      c.fill();
      c.fillStyle = css("--superficie"); c.textAlign = "left"; c.textBaseline = "middle";
      c.fillText(txt, x0 + 6, py + 0.5);
      c.restore();
    },
  };
  tGraf = new Chart($("ho-tgraf"), {
    type: "line", data: { datasets: ds }, plugins: [etiquetaSP],
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, parsing: false, normalized: true,
      interaction: { mode: "index", intersect: false },
      scales: {
        x: { type: "linear", min: pts[0][0], max: pts[pts.length - 1][0], grid: { display: false }, border: { color: rej },
             afterBuildTicks: (ax) => {
               const paso = (horas === 8 ? 1 : horas === 24 ? 2 : 24) * 3600e3, t = [], f = new Date(ax.min);
               f.setMinutes(0, 0, 0); if (horas > 24) f.setHours(0);
               for (let v = f.getTime(); v <= ax.max; v += paso) if (v >= ax.min) t.push({ value: v });
               ax.ticks = t; },
             ticks: { color: t2, autoSkip: false, maxRotation: 0,
                      callback: (v) => horas > 24 ? new Date(v).toLocaleDateString("es-MX", { weekday: "short", day: "2-digit" }) : hhmm(v) } },
        y: { grace: "8%", grid: { color: rej }, border: { display: false }, afterFit: (ax) => { ax.width = Math.max(ax.width, 76); },
             ticks: { color: t2, callback: (v) => nf1.format(v) + u } },
      },
      plugins: {
        legend: { position: "top", align: "end", labels: { color: t2, boxWidth: 12, boxHeight: 12, filter: (it) => !it.text.startsWith("_") } },
        tooltip: { backgroundColor: css("--superficie"), titleColor: css("--texto"), bodyColor: t2, borderColor: rej, borderWidth: 1, padding: 10,
          filter: (c) => !c.dataset._banda,
          callbacks: { title: (it) => fecha(it[0].parsed.x),
            label: (c) => ` ${c.dataset.label}: ${c.parsed.y == null ? "sin dato" : grados(c.parsed.y, u)}`
              + (!z && !c.dataset._prom && c.parsed.y != null && esNum(pts[c.dataIndex][2 + 2 * c.dataset._i]) && !(S[c.dataIndex]?.sp != null && Math.abs(S[c.dataIndex].sp - pts[c.dataIndex][2 + 2 * c.dataset._i]) < 0.05)
                 ? ` (SP ${grados(pts[c.dataIndex][2 + 2 * c.dataset._i], u)})` : "")
              + (c.dataset._prom && c.dataset.label.startsWith("Prom") && S[c.dataIndex]?.n ? ` · ${S[c.dataIndex].n} zona${S[c.dataIndex].n === 1 ? "" : "s"}` : "") } },
      },
    },
  });
}
document.querySelectorAll("#ho-trangos button").forEach((b) => (b.onclick = () => { tHoras = +b.dataset.h; cargarTemp(); }));

// ---------- controles del periodo
document.querySelectorAll(".ho-ctl [data-modo]").forEach((b) => (b.onclick = () => {
  modo = b.dataset.modo;
  document.querySelectorAll(".ho-ctl [data-modo]").forEach((x) => x.setAttribute("aria-pressed", String(x === b)));
  if (modo === "rango") { rango = { desde: $("ho-desde").value, hasta: $("ho-hasta").value }; cargar(); }
  else if (resumenes[maq]?.dias) { datos = resumenes[maq]; pintar(); if (Date.now() - ultimaCarga > 30_000) cargar(); }
  else cargar();
}));
$("ho-ver").onclick = () => {
  const a = $("ho-desde").value, b = $("ho-hasta").value;
  if (!a || !b) return;
  rango = a <= b ? { desde: a, hasta: b } : { desde: b, hasta: a };
  if (aFechaMs(rango.hasta) - aFechaMs(rango.desde) > 30 * 86400e3) {
    $("ho-error").hidden = false; $("ho-error").textContent = "El rango puede ser de máximo 31 días."; return;
  }
  cargar();
};
const aFechaMs = (s) => Date.UTC(+s.slice(0, 4), +s.slice(5, 7) - 1, +s.slice(8, 10));
$("ho-7").onclick = () => { const h = datos?.hoy || iso(new Date()); $("ho-desde").value = sumarDias(h, -6); $("ho-hasta").value = h; $("ho-ver").onclick(); };
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { if (datos && document.body.classList.contains("en-hornos")) { pintar(); pintarSerie(); } });
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { if (temp && document.body.classList.contains("en-hornos")) pintarTemp(); });

// ---------- menú de máquinas: una tarjeta por grupo (GAT) o por máquina sin grupo
async function resumen(clave) {
  const u = unidad(maquinas().find((m) => m.clave === clave) || { clave });
  try {
    const d = await pedir(`/api/hornos/${clave}`);
    d._t = Date.now(); resumenes[clave] = d; pintarTarjeta(u);
  } catch (e) {
    const c = $("maq-" + u); if (c) { c.querySelector(".pill").className = "pill gris"; c.querySelector(".pill span:last-child").textContent = "Sin datos"; c.title = e.message; }
  }
}
function pintarTarjeta(u) {
  const c = $("maq-" + u); if (!c) return;
  const vis = miembros(u).filter((m) => puede(m.clave));
  let n = 0, tot = 0, sin = 0, enc = 0, alguno = false;
  for (const m of vis) {
    const d = resumenes[m.clave], b = c.querySelector(`[data-m="${m.clave}"]`);
    if (!d?.actual) continue;
    alguno = true;
    const a = d.actual, k = a.filter((x) => x.estado === "act").length;
    n += k; tot += a.length; sin += a.filter((x) => x.estado === "sin").length;
    const hoy = (d.dias || []).find((x) => x.dia === d.hoy);
    if (hoy) enc += hoy.total.reduce((s, x) => s + (x.r.enc || 0), 0);
    if (b) b.textContent = `${k}/${a.length}`;
  }
  if (!alguno) return;
  const pill = c.querySelector(".pill"), k = n ? "act" : sin === tot ? "sin" : "ina";
  pill.className = "pill"; pill.style.background = `color-mix(in srgb, var(${k === "act" ? "--st-run" : "--st-uso"}) 16%, transparent)`;
  pill.querySelector(".d").className = "d " + EST[k].cl;
  pill.querySelector("span:last-child").textContent = sin === tot ? "Sin dato" : `${n} de ${tot} quemadores activos`;
  const e = c.querySelector("[data-v=enc]"); if (e) e.textContent = n0(enc);
}
// Las tarjetas van en Conveyor > Mantenimiento ("elige un apartado"), junto a la de Phoenix.
window.pintarMenuHornos = () => {
  const grid = $("mant-grid"); if (!grid) return;
  for (const u of unidades()) {
    const ms = miembros(u), vis = ms.filter((m) => puede(m.clave)), grupo = ms[0].grupoClave ? ms[0].grupo : null;
    let c = $("maq-" + u);
    const firma = vis.map((m) => m.clave).join(",");
    if (c && c.dataset.firma !== firma) { c.remove(); c = null; }     // cambió lo que el perfil ve
    if (!vis.length) continue;
    if (!c) {
      c = el("a", "maq-card"); c.id = "maq-" + u; c.dataset.firma = firma;
      const cab = el("div", "maq-card-cab"), izq = el("div");
      izq.append(el("h2", null, grupo || ms[0].nombre),
                 el("div", "nota", grupo ? "Hornos: " + vis.map((m) => m.pestana.toLowerCase()).join(" y ") + " · quemadores, válvula y llama" : ms[0].descripcion || ""));
      const pill = el("span", "pill gris"); pill.append(el("span", "d"), el("span", null, "Cargando…"));
      cab.append(izq, pill);
      const mini = el("div", "maq-mini");
      for (const m of vis.slice(0, 2)) {
        const b = el("div"), v = el("b", null, "–"); v.dataset.m = m.clave;
        b.append(v, el("span", null, grupo ? `activos en ${m.pestana.toLowerCase()}` : "quemadores activos")); mini.append(b);
      }
      const b = el("div"), v = el("b", null, "–"); v.dataset.v = "enc"; b.append(v, el("span", null, "encendidos hoy")); mini.append(b);
      const dl = el("dl", "maq-secc"); dl.append(el("dt", null, "Pestañas"), el("dd", null, grupo ? vis.map((m) => m.pestana).join(" · ") : "Quemadores"));
      c.append(cab, mini, dl, el("span", "btn maq-entrar", "Entrar →"));
      c.onclick = (e) => { e.preventDefault(); window.entrarMaquina(u, false); };
      grid.append(c);
    }
    c.href = hashDePestana(vis[0].clave, false);
    pintarTarjeta(u);
    for (const m of vis)
      if (Date.now() - (resumenes[m.clave]?._t || 0) > 55_000) { resumenes[m.clave] = { ...(resumenes[m.clave] || {}), _t: Date.now() }; resumen(m.clave); }
  }
};

// ---------- pestañas del grupo (Secado, Curado, ...): en la segunda barra del Conveyor > Mantenimiento
function pintarPestanas(m, gasSel = false, tendSel = false) {
  const nav = $("sub-ho"); nav.replaceChildren();
  const vis = miembros(unidad(m)).filter((x) => puede(x.clave));
  for (const x of vis) {
    const b = el("button", null, m.grupoClave ? x.pestana : "Quemadores");
    b.type = "button"; b.setAttribute("role", "tab"); b.setAttribute("aria-selected", String(!gasSel && !tendSel && x.clave === m.clave));
    b.onclick = () => { if (enGas || x.clave !== maq) window.entrarMaquina(x.clave, false); };
    nav.append(b);
  }
  if (vis.length) {                                             // Tendencias: salud de los quemadores del grupo
    const b = el("button", null, "Tendencias");
    b.type = "button"; b.setAttribute("role", "tab"); b.setAttribute("aria-selected", String(tendSel));
    b.title = "Salud de los quemadores: válvula para sostener la temperatura, llama y encendidos";
    b.onclick = () => { if (!tendSel) window.entrarMaquina("tend-" + unidad(m), false); };
    nav.append(b);
  }
  if (config.gas && config.gas.grupo === unidad(m)) {          // Gas: solo en la compu de la página
    const b = el("button", null, "Gas");
    b.type = "button"; b.setAttribute("role", "tab"); b.setAttribute("aria-selected", String(gasSel));
    b.title = "Flujo, consumo y costo del gas (solo en la compu de la página)";
    b.onclick = () => { if (!enGas) window.entrarMaquina("gas", false); };
    nav.append(b);
  }
}
/** Muestra los quemadores o la pestaña Gas dentro de la misma vista. */
function verGas(si, tend = false) {
  enGas = si || tend;
  $("ho-main").hidden = enGas; $("ho-tele").hidden = enGas;
  $("gas-main").hidden = !si; $("gas-tele").hidden = !si;
  $("hs-main").hidden = !tend;
}

// ---------- abrir una máquina (lo llama app.js)
let iniciado = false;
window.mostrarHornos = (clave) => {
  if (clave === "gas") {
    const g = maquinas().find((x) => unidad(x) === config.gas?.grupo && puede(x.clave)); if (!g) return;
    verGas(true);
    $("maq-sub").textContent = "Gas natural de los quemadores: flujo, consumo y costo";
    pintarPestanas(g, true);
    window.mostrarGas?.();                                        // gas.js
    return;
  }
  if (esTend(clave)) {
    const u = clave.slice(5), g = miembros(u).find((x) => puede(x.clave)); if (!g) return;
    verGas(false, true);
    $("maq-sub").textContent = "Salud de los quemadores: válvula para sostener la temperatura, llama y encendidos";
    pintarPestanas(g, false, true);
    window.mostrarSaludHornos?.(u, miembros(u).filter((x) => puede(x.clave)));   // hornos_tend.js
    return;
  }
  verGas(false);
  const m = maquinas().find((x) => x.clave === clave); if (!m) return;
  if (maq !== clave) {
    maq = clave; modo = "hoy"; rango = null; qSel = null; serie = null; diaSel = null;
    datos = resumenes[clave]?.dias ? resumenes[clave] : null;
    document.querySelectorAll(".ho-ctl [data-modo]").forEach((x) => x.setAttribute("aria-pressed", String(x.dataset.modo === "hoy")));
    if (graf) { graf.destroy(); graf = null; }
    $("ho-ahora").replaceChildren(); $("ho-tiles").replaceChildren();
    temp = null; zSel = null; if (tGraf) { tGraf.destroy(); tGraf = null; }
    $("ho-zonas").replaceChildren(); $("ho-temp-bloque").hidden = true;
  }
  $("maq-sub").textContent = m.grupoClave ? `${m.nombre}: quemadores, válvula y calidad de llama` : "Quemadores: activo, válvula y calidad de llama";
  pintarPestanas(m);
  if (datos) pintar();
  if (!datos || Date.now() - ultimaCarga > 20_000) cargar();
  else cargarSerie();
  cargarTemp();
  if (!iniciado) {
    iniciado = true;
    setInterval(() => {                         // cada 60 s mientras se ve (los datos llegan por lotes)
      if (document.hidden) return;
      const b = document.body.classList;
      if (b.contains("en-hornos") && !b.contains("en-menu") && !enGas) {
        if (modo !== "rango" || rango?.hasta >= datos?.hoy) cargar();
        else { const k = maq; resumen(k).then(() => { if (k === maq && resumenes[k]?.dias) pintarAhora(resumenes[k]); }); }   // "Ahora" sigue al día aunque se vea un rango pasado
        cargarSerie(); cargarTemp();
      }
    }, 60_000);
  }
};
})();
