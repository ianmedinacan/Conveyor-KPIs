/* Máquinas de focos (Groover 1, ...): tarjeta en el menú de máquinas y pestaña Estados.
   Solo pide datos a /api/focos/<clave> y los dibuja. Va en su propio bloque (usa $, pedir, config,
   puede, diaCorto, NOMBRES_PEST de app.js). */
(() => {
"use strict";

const EST = {
  run:   { t: "Corriendo",                   tc: "Corriendo",         ic: "▶", foco: "foco verde" },
  setup: { t: "Set up",                      tc: "Set up",            ic: "⚙", foco: "foco amarillo" },
  falla: { t: "Falla / paro de emergencia",  tc: "Falla / paro",      ic: "!", foco: "foco rojo" },
  uso:   { t: "Encendida sin uso",           tc: "Encendida sin uso", ic: "–", foco: "los tres focos apagados" },
  sin:   { t: "Sin dato",                    tc: "Sin dato",          ic: "?", foco: "sin comunicación con el colector o el PLC" },
};
const ORDEN = ["run", "setup", "falla", "uso", "sin"];
const TURNOS = { 1: "07:00–16:30", 2: "16:30–01:00", 3: "01:00–07:00" };

const maquinas = () => (config.maquinasFocos || []);
window.esFocos = (clave) => maquinas().some((m) => m.clave === clave);

const el = (tag, clase, texto) => { const e = document.createElement(tag); if (clase) e.className = clase; if (texto != null) e.textContent = texto; return e; };
const hhmm = (ms) => new Date(ms).toLocaleTimeString("es-MX", { hour: "2-digit", minute: "2-digit", hour12: false });
const fmt = (seg) => {
  if (!esNum(seg)) return "–";
  const min = Math.round(seg / 60), h = Math.floor(min / 60), m = min % 60;
  if (h >= 48) return `${Math.floor(h / 24)} d ${h % 24} h`;
  return h ? (m ? `${h} h ${m} min` : `${h} h`) : `${m} min`;
};
const pc = (x) => (esNum(x) && isFinite(x) ? nf1.format(x * 100).replace(/[.,]0$/, "") + " %" : "–");
const total = (seg) => ORDEN.reduce((s, k) => s + (seg?.[k] || 0), 0);
// Los % van sobre todo el tiempo medido, "sin dato" incluido (también se grafica).
// Aparte, en la tarjeta de Corriendo, el % sobre el tiempo con dato.
const conDato = (seg) => total(seg) - (seg?.sin || 0);
const sw = (k) => el("span", "sw st-" + k);
function sumar(lista) {                          // suma resúmenes {seg, veces, fallaMaxSeg}
  const r = { seg: {}, veces: {}, fallaMaxSeg: 0 };
  for (const k of ORDEN) { r.seg[k] = 0; r.veces[k] = 0; }
  for (const x of lista) {
    if (!x) continue;
    for (const k of ORDEN) { r.seg[k] += x.seg?.[k] || 0; r.veces[k] += x.veces?.[k] || 0; }
    r.fallaMaxSeg = Math.max(r.fallaMaxSeg, x.fallaMaxSeg || 0);
  }
  return r;
}

// ---------- tooltip único (pastel, línea de tiempo e histórico)
const tip = $("fo-tip");
function verTip(e, titulo, filas, pie) {
  tip.replaceChildren(el("b", null, titulo));
  for (const [k, txt] of filas) { const d = el("div"); d.append(sw(k), el("span", null, EST[k].t), el("span", null, txt)); tip.append(d); }
  if (pie) tip.append(el("div", "nota", pie));
  tip.hidden = false;
  const x = Math.min(e.clientX + 14, innerWidth - tip.offsetWidth - 8), y = Math.min(e.clientY + 14, innerHeight - tip.offsetHeight - 8);
  tip.style.left = x + "px"; tip.style.top = y + "px";
}
const ocultarTip = () => (tip.hidden = true);
function conTip(nodo, fn) { nodo.addEventListener("mousemove", (e) => fn(e)); nodo.addEventListener("mouseleave", ocultarTip); }

// ---------- rayas para "sin dato" dentro de las donas (un solo patrón para toda la página)
{
  const NS = "http://www.w3.org/2000/svg", svg = document.createElementNS(NS, "svg");
  svg.setAttribute("width", 0); svg.setAttribute("height", 0); svg.setAttribute("aria-hidden", "true"); svg.style.position = "absolute";
  svg.innerHTML = `<defs><pattern id="fo-rayas" width="5" height="5" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
    <rect width="5" height="5" style="fill:var(--st-sin)"></rect><rect width="1.6" height="5" style="fill:var(--texto-3);opacity:.45"></rect></pattern></defs>`;
  document.body.prepend(svg);
}

// ---------- dona (SVG)
function dona(segTodo, r, grosor, centro, sub) {
  const seg = segTodo;
  const NS = "http://www.w3.org/2000/svg", t = total(seg);
  const svg = document.createElementNS(NS, "svg");
  svg.setAttribute("width", 2 * r); svg.setAttribute("height", 2 * r); svg.setAttribute("viewBox", `0 0 ${2 * r} ${2 * r}`);
  svg.setAttribute("role", "img"); svg.setAttribute("aria-label", `${centro} ${sub}`);
  const ri = r - grosor, p = (rad, a) => `${(r + rad * Math.cos(a)).toFixed(2)} ${(r + rad * Math.sin(a)).toFixed(2)}`;
  const anillo = `M ${p(r, 0)} A ${r} ${r} 0 1 1 ${p(r, Math.PI)} A ${r} ${r} 0 1 1 ${p(r, 0)} Z M ${p(ri, 0)} A ${ri} ${ri} 0 1 0 ${p(ri, Math.PI)} A ${ri} ${ri} 0 1 0 ${p(ri, 0)} Z`;
  const path = (d, clase) => { const x = document.createElementNS(NS, "path"); x.setAttribute("d", d); x.setAttribute("class", clase); x.setAttribute("fill-rule", "evenodd"); svg.append(x); return x; };
  if (!t) path(anillo, "vacia");
  let ang = -Math.PI / 2;
  for (const k of ORDEN) {
    const v = seg[k] || 0; if (!v || !t) continue;
    const a0 = ang, a1 = ang + 2 * Math.PI * v / t; ang = a1;
    const big = a1 - a0 > Math.PI ? 1 : 0;
    const x = path(a1 - a0 >= 2 * Math.PI - 1e-6 ? anillo
      : `M ${p(r, a0)} A ${r} ${r} 0 ${big} 1 ${p(r, a1)} L ${p(ri, a1)} A ${ri} ${ri} 0 ${big} 0 ${p(ri, a0)} Z`, "st-" + k);
    conTip(x, (e) => verTip(e, EST[k].t, [[k, `${fmt(v)} · ${pc(v / t)}`]]));
  }
  const txt = (y, size, clase, texto) => { const x = document.createElementNS(NS, "text"); x.setAttribute("x", r); x.setAttribute("y", y);
    x.setAttribute("text-anchor", "middle"); x.setAttribute("font-size", size); if (clase) x.setAttribute("class", clase);
    if (!clase) x.setAttribute("font-weight", "600"); x.textContent = texto; svg.append(x); };
  const g = r > 80;
  txt(r - 2, g ? 30 : 17, null, centro); txt(r + (g ? 20 : 14), g ? 13 : 11, "sub", sub);
  const caja = el("div", "dona"); caja.append(svg); return caja;
}
function leyenda(seg) {
  const t = total(seg), L = el("div", "leyenda");
  for (const k of ORDEN) L.append(sw(k), el("span", null, EST[k].t), el("span", "v", fmt(seg[k] || 0)),
                                  el("span", "p", t ? pc((seg[k] || 0) / t) : "–"));
  return L;
}
function leyendaHoriz(id, conFuturo) {
  const L = $(id); L.replaceChildren();
  for (const k of ORDEN) { const s = el("span"); s.append(sw(k), EST[k].t); L.append(s); }
  if (conFuturo) { const s = el("span"), f = el("span", "sw fut"); s.append(f, "aún no pasa / aún no llega"); L.append(s); }
}

// ---------- estado de la pantalla
let maq = null;                 // clave de la máquina abierta
let modo = "hoy";               // hoy | turno | rango
let rango = null;               // { desde, hasta } en modo rango
let datos = null;               // última respuesta
let ultimaCarga = 0;
const resumenes = {};           // clave -> respuesta de los últimos 7 días (para el menú)

async function cargar() {
  if (!maq) return;
  const q = modo === "rango" && rango ? `?desde=${rango.desde}&hasta=${rango.hasta}` : "";
  ultimaCarga = Date.now();
  try {
    const d = await pedir(`/api/focos/${maq}${q}`);
    if (!q) { d._t = Date.now(); resumenes[maq] = d; }
    datos = d; $("fo-error").hidden = true;
    pintar();
  } catch (e) {
    $("fo-error").hidden = false; $("fo-error").textContent = "No se pudo leer el estado de la máquina: " + e.message;
  }
}

function pintarColector(d) {
  const c = d.colector || {}, pill = $("fo-colector");
  const caido = c.caido !== false;
  pill.className = "pill " + (caido ? "mal" : c.estado === "OK" ? "ok" : "mal");
  pill.lastElementChild.textContent = !c.estado ? "Sin colector" : caido ? `Colector sin latir hace ${fmt(c.segundosSinLatido || 0)}` : `Colector ${c.estado}`;
  const dd = $("fo-datos"); dd.replaceChildren();
  if (c.ultimoEnvio) {
    const min = Math.max(0, Math.floor((d.ahora - c.ultimoEnvio) / 60000));
    dd.append("Datos de telemetría hasta ", el("b", null, hhmm(c.ultimoEnvio)), ` (último lote hace ${min < 1 ? "menos de 1 min" : fmt(min * 60)})`);
    dd.title = "El colector manda los datos por lotes: el estado de ahora puede ir unos minutos atrás.";
  }
}

function seleccion() {        // qué resúmenes se muestran según el modo
  const dias = datos.dias || [], hoy = dias.find((x) => x.dia === datos.hoy) || dias[dias.length - 1];
  if (modo === "rango") {
    const tot = sumar(dias.map((x) => x.total));
    const turnos = [1, 2, 3].map((n) => ({ n, r: sumar(dias.map((x) => x.turnos.find((t) => t.n === n)?.r)) }));
    return { tot, turnos, titulo: dias.length ? `Del ${diaCorto(dias[0].dia)} al ${diaCorto(dias[dias.length - 1].dia)}` : "Sin días", nDias: dias.length };
  }
  if (!hoy) return { tot: sumar([]), turnos: [], titulo: "" };
  const turnos = hoy.turnos.map((t) => ({ n: t.n, r: t.r, ini: t.ini, fin: t.fin }));
  if (modo === "turno") {
    const t = hoy.turnos.find((x) => datos.ahora >= x.ini && datos.ahora < x.fin) || hoy.turnos[0];
    return { tot: t.r, turnos, actual: t.n, titulo: `Turno ${t.n} (${TURNOS[t.n]}) · ${diaCorto(hoy.dia)}, de ${hhmm(t.ini)} a ${hhmm(Math.min(datos.hastaDatos, t.fin))}` };
  }
  return { tot: hoy.total, turnos, titulo: `Hoy, ${diaCorto(hoy.dia)}, de 07:00 a ${hhmm(Math.min(datos.hastaDatos ?? hoy.medidoHasta, hoy.fin))}`,
           actual: hoy.turnos.find((x) => datos.ahora >= x.ini && datos.ahora < x.fin)?.n };
}

function pintar() {
  if (!datos) return;
  const d = datos;
  $("fo-titulo").textContent = `Estados del ${d.maquina.nombre}`;
  pintarColector(d);
  const S = seleccion();
  $("fo-periodo").textContent = modo === "rango" ? `${S.nDias} día${S.nDias === 1 ? "" : "s"} de producción (07:00 a 07:00)`
                                                  : `Día de producción ${diaCorto(d.hoy)}, de 07:00 a 07:00 · en curso`;
  ["fo-desde", "fo-hasta", "fo-ver", "fo-7"].forEach((id) => ($(id).disabled = modo !== "rango"));
  if (modo !== "rango" || !rango) {
    const dias = d.dias || []; if (dias.length) { $("fo-desde").value = dias[0].dia; $("fo-hasta").value = dias[dias.length - 1].dia; }
  }
  $("fo-desde").max = $("fo-hasta").max = d.hoy;
  const faltan = ["verde", "amarillo", "rojo"].filter((c) => !(d.tagsEncontrados || []).includes(c));
  if (faltan.length) { $("fo-error").hidden = false; $("fo-error").textContent = `No se encontró el tag del foco ${faltan.join(", ")} de ${d.maquina.nombre} en telemetria.tags (o está inactivo).`; }

  pintarAhora(resumenes[maq]?.dias ? resumenes[maq] : d);      // el estado de ahora, aunque se vea un rango pasado
  pintarTiles(S.tot, modo === "rango" ? null : S.titulo);
  // pastel
  $("fo-pastel-nota").textContent = S.titulo;
  const T = total(S.tot.seg);
  $("fo-pastel").replaceChildren(dona(S.tot.seg, 120, 34, T ? pc(S.tot.seg.run / T) : "–", "corriendo"), leyenda(S.tot.seg));
  // por turno
  $("fo-turnos-nota").textContent = modo === "rango" ? "Suma de cada turno en los días del rango" : "Turnos del día de producción de hoy";
  const ct = $("fo-turnos"); ct.replaceChildren();
  for (const t of S.turnos) {
    const tt = total(t.r.seg), caja = el("div", "fo-turno" + (S.actual === t.n && modo !== "rango" ? " actual" : ""));
    const estado = modo === "rango" ? "" : d.ahora < t.ini ? " · aún no empieza" : d.ahora < t.fin ? " · en curso" : "";
    caja.append(el("h4", null, `Turno ${t.n}`), el("p", "nota", TURNOS[t.n] + estado),
                dona(t.r.seg, 62, 16, tt ? pc(t.r.seg.run / tt) : "–", "corriendo"));
    const mini = el("div", "mini");
    mini.append(`Set up ${fmt(t.r.seg.setup)} · Falla ${fmt(t.r.seg.falla)}`, el("br"), `Sin uso ${fmt(t.r.seg.uso)}` + (t.r.seg.sin ? ` · Sin dato ${fmt(t.r.seg.sin)}` : ""));
    caja.append(mini); ct.append(caja);
  }
  pintarLineas(d);
  pintarHistorico(d);
}

function pintarAhora(d) {
  const A = $("fo-ahora"); A.replaceChildren();
  const a = d.actual, caido = d.colector?.caido !== false;
  if (!a) { A.className = "fo-ahora e-sin"; A.append(el("span", "nota", "Todavía no hay datos de esta máquina.")); return; }
  A.className = "fo-ahora e-" + a.estado;
  const ic = el("span", "fo-ico st-" + a.estado, EST[a.estado].ic); ic.setAttribute("aria-hidden", "true");
  const txt = el("div");
  const desde = a.desdeAntes ? `desde antes de las ${hhmm(a.desde)}` : `desde las ${hhmm(a.desde)} (hace ${fmt((a.hasta - a.desde) / 1000)})`;
  txt.append(el("div", "grande", EST[a.estado].t),
             el("p", "nota", `${desde} · ${EST[a.estado].foco}` + (caido ? "" : ` · datos hasta las ${hhmm(a.hasta)}`)));
  A.append(ic, txt);
  if (a.anterior) A.append(el("span", "nota antes", `Antes: ${EST[a.anterior.estado].t.toLowerCase()} ${fmt((a.anterior.fin - a.anterior.ini) / 1000)} (${hhmm(a.anterior.ini)}–${hhmm(a.anterior.fin)})`));
}

function pintarTiles(r, titulo) {
  const T = total(r.seg), CD = conDato(r.seg), C = $("fo-tiles"); C.replaceChildren();
  const veces = (n) => `${n} ${n === 1 ? "vez" : "veces"}`;
  const sub = {
    run: `${pc(r.seg.run / T)} del tiempo medido` + (r.seg.sin && CD ? ` · ${pc(r.seg.run / CD)} del tiempo con dato` : ""),
    setup: `${pc(r.seg.setup / T)} · ${veces(r.veces.setup)}`,
    falla: `${pc(r.seg.falla / T)} · ${r.veces.falla} falla${r.veces.falla === 1 ? "" : "s"}` + (r.fallaMaxSeg ? ` · la más larga ${fmt(r.fallaMaxSeg)}` : ""),
    uso: `${pc(r.seg.uso / T)} · ${veces(r.veces.uso)}`,
    sin: `${pc(r.seg.sin / T)} · colector o PLC sin comunicación` + (r.veces.sin ? ` · ${veces(r.veces.sin)}` : ""),
  };
  for (const k of ORDEN) {
    const t = el("div", "tile"), lab = el("span", "t-label"); lab.append(sw(k), EST[k].tc);
    const todo = T, barra = el("div", "barrita"), i = el("i", "st-" + k);
    i.style.width = (todo ? (100 * (r.seg[k] || 0)) / todo : 0) + "%"; barra.append(i);
    t.append(lab, el("span", "t-valor", fmt(r.seg[k] || 0)), el("span", "t-sub", T ? sub[k] : "sin datos en el periodo"), barra);
    C.append(t);
  }
  const t = el("div", "tile");
  t.append(el("span", "t-label", "Tiempo medido"), el("span", "t-valor", fmt(T)),
           el("span", "t-sub", (r.seg.sin ? `${fmt(CD)} con dato · ` : "") + (titulo ? "lo que aún no pasa no cuenta" : "suma de los días del rango")));
  C.append(t);
}

function pintarLineas(d) {
  const G = $("fo-gantt"); G.replaceChildren();
  const lineas = modo === "rango" ? d.lineas : d.lineas.slice(0, 2);
  const hasta = d.hastaDatos ?? d.ahora;
  for (const L of lineas) {
    const fila = el("div", "fila"), pista = el("div", "pista");
    fila.append(el("span", "nota", L.dia === d.hoy ? `${diaCorto(L.dia)} (hoy)` : diaCorto(L.dia)));
    const largo = L.fin - L.ini;
    for (const [a, b, k] of L.tramos) {
      const s = el("div", "seg st-" + k); s.style.left = (100 * (a - L.ini)) / largo + "%"; s.style.width = (100 * (b - a)) / largo + "%";
      conTip(s, (e) => verTip(e, `${diaCorto(L.dia)} · ${hhmm(a)}–${hhmm(b)}`, [[k, fmt((b - a) / 1000)]]));
      pista.append(s);
    }
    if (hasta < L.fin) { const f = el("div", "futuro"); f.style.left = (100 * (Math.max(hasta, L.ini) - L.ini)) / largo + "%"; pista.append(f); }
    fila.append(pista); G.append(fila);
  }
  const eje = el("div", "eje"), marcas = el("div");
  ["07:00", "09:00", "11:00", "13:00", "15:00", "17:00", "19:00", "21:00", "23:00", "01:00", "03:00", "05:00", "07:00"].forEach((x) => marcas.append(el("span", null, x)));
  eje.append(el("span"), marcas); G.append(eje);
  leyendaHoriz("fo-ley-g", true);
}

function pintarHistorico(d) {
  const H = $("fo-hist"); H.replaceChildren();
  const dias = d.dias || [];
  const ejey = el("div", "ejey"); ["24 h", "20 h", "16 h", "12 h", "8 h", "4 h", "0"].forEach((x) => ejey.append(el("span", null, x)));
  const area = el("div", "area"), ejex = el("div", "ejex");
  const hueco = dias.length > 40 ? 2 : dias.length > 15 ? 6 : 14;
  H.style.setProperty("--hueco", hueco + "px");
  area.style.background = `repeating-linear-gradient(to top, transparent 0 ${240 / 6 - 1}px, var(--rejilla) ${240 / 6 - 1}px ${240 / 6}px)`;
  const cada = Math.ceil(dias.length / 16);
  dias.forEach((x, i) => {
    const col = el("div", "col");
    for (const k of ORDEN) {
      const v = x.total.seg[k] || 0; if (!v) continue;
      const b = el("i", "st-" + k); b.style.height = `calc(${(100 * v) / 86400}% - 2px)`; col.append(b);
    }
    const T = total(x.total.seg);
    conTip(col, (e) => verTip(e, `${diaCorto(x.dia)}${x.dia === d.hoy ? " (hoy, hasta el último dato)" : ""}`,
      ORDEN.map((k) => [k, `${fmt(x.total.seg[k] || 0)} · ${T ? pc((x.total.seg[k] || 0) / T) : "–"}`]),
      `${x.total.veces.falla} falla${x.total.veces.falla === 1 ? "" : "s"}` + (x.total.fallaMaxSeg ? ` · la más larga ${fmt(x.total.fallaMaxSeg)}` : "")));
    area.append(col);
    ejex.append(el("span", null, i % cada === 0 ? (dias.length > 10 ? x.dia.slice(8, 10) + "/" + x.dia.slice(5, 7) : diaCorto(x.dia)) : ""));
  });
  H.append(ejey, area, ejex);
  leyendaHoriz("fo-ley-h", false);
  tablaDatos("fo-tabla", ["Día", "Corriendo", "Set up", "Falla / paro", "Sin uso", "Sin dato", "% corriendo", "Fallas"],
    dias.map((x) => { const T = total(x.total.seg), s = x.total.seg;
      return [diaCorto(x.dia), fmt(s.run), fmt(s.setup), fmt(s.falla), fmt(s.uso), fmt(s.sin), T ? pc(s.run / T) : "–", n0(x.total.veces.falla)]; }));
}

// ---------- controles
document.querySelectorAll(".fo-ctl [data-modo]").forEach((b) => (b.onclick = () => {
  modo = b.dataset.modo;
  document.querySelectorAll(".fo-ctl [data-modo]").forEach((x) => x.setAttribute("aria-pressed", String(x === b)));
  if (modo === "rango") { rango = { desde: $("fo-desde").value, hasta: $("fo-hasta").value }; cargar(); }
  else if (resumenes[maq]) { datos = resumenes[maq]; pintar(); if (Date.now() - ultimaCarga > 30_000) cargar(); }
  else cargar();
}));
$("fo-ver").onclick = () => {
  const a = $("fo-desde").value, b = $("fo-hasta").value;
  if (!a || !b) return;
  rango = a <= b ? { desde: a, hasta: b } : { desde: b, hasta: a };
  cargar();
};
$("fo-7").onclick = () => { const h = datos?.hoy || iso(new Date()); $("fo-desde").value = sumarDias(h, -6); $("fo-hasta").value = h; $("fo-ver").onclick(); };
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => pintar());

// ---------- menú de máquinas: una tarjeta por máquina de focos
async function resumen(clave) {
  try {
    const d = await pedir(`/api/focos/${clave}`);
    d._t = Date.now(); resumenes[clave] = d; pintarTarjeta(clave);
  } catch (e) {
    const c = $("maq-" + clave); if (c) { c.querySelector(".pill").className = "pill gris"; c.querySelector(".pill span:last-child").textContent = "Sin datos"; c.title = e.message; }
  }
}
function pintarTarjeta(clave) {
  const c = $("maq-" + clave), d = resumenes[clave]; if (!c || !d) return;
  const hoy = (d.dias || []).find((x) => x.dia === d.hoy), r = hoy?.total, T = total(r?.seg), a = d.actual;
  const pill = c.querySelector(".pill");
  pill.className = "pill"; pill.style.background = a ? `color-mix(in srgb, var(--st-${a.estado}) 16%, transparent)` : "";
  pill.querySelector(".d").className = "d st-" + (a?.estado || "sin");
  pill.querySelector("span:last-child").textContent = a ? EST[a.estado].tc + (a.desdeAntes ? "" : ` · desde ${hhmm(a.desde)}`) : "Sin datos";
  c.querySelector("[data-v=run]").textContent = T ? pc(r.seg.run / T) : "–";
  c.querySelector("[data-v=setup]").textContent = r ? fmt(r.seg.setup) : "–";
  c.querySelector("[data-v=falla]").textContent = r ? fmt(r.seg.falla) : "–";
  c.querySelector("[data-v=fallas]").textContent = r ? `en falla hoy (${r.veces.falla})` : "en falla hoy";
}
window.pintarMenuFocos = () => {
  const grid = $("maq-grid");
  for (const m of maquinas()) {
    let c = $("maq-" + m.clave);
    if (!puede(m.clave)) { c?.remove(); continue; }
    if (!c) {
      c = el("a", "maq-card"); c.id = "maq-" + m.clave;
      const cab = el("div", "maq-card-cab"), izq = el("div");
      izq.append(el("h2", null, m.nombre), el("div", "nota", m.descripcion || ""));
      const pill = el("span", "pill gris"); pill.append(el("span", "d"), el("span", null, "Cargando…"));
      cab.append(izq, pill);
      const mini = el("div", "maq-mini");
      for (const [k, sub] of [["run", "corriendo hoy"], ["setup", "en set up hoy"], ["falla", "en falla hoy"]]) {
        const b = el("div"), v = el("b", null, "–"); v.dataset.v = k; const s = el("span", null, sub); if (k === "falla") s.dataset.v = "fallas";
        b.append(v, s); mini.append(b);
      }
      const dl = el("dl", "maq-secc"); dl.append(el("dt", null, "Máquina"), el("dd", null, "Estados"));
      c.append(cab, mini, dl, el("span", "btn maq-entrar", "Entrar →"));
      c.onclick = (e) => { e.preventDefault(); window.entrarMaquina(m.clave, true); };
      grid.append(c);
    }
    c.href = hashDePestana(m.clave, false);
    pintarTarjeta(m.clave);
    if (Date.now() - (resumenes[m.clave]?._t || 0) > 55_000) { resumenes[m.clave] = { ...(resumenes[m.clave] || {}), _t: Date.now() }; resumen(m.clave); }
  }
};

// ---------- abrir una máquina (lo llama app.js)
let iniciado = false;
window.mostrarFocos = (clave) => {
  const m = maquinas().find((x) => x.clave === clave); if (!m) return;
  if (maq !== clave) { maq = clave; modo = "hoy"; rango = null; datos = resumenes[clave]?.dias ? resumenes[clave] : null;
    document.querySelectorAll(".fo-ctl [data-modo]").forEach((x) => x.setAttribute("aria-pressed", String(x.dataset.modo === "hoy"))); }
  $("maq-nombre").textContent = m.nombre;
  $("maq-sub").textContent = "Estado de la máquina por sus focos (stacklight)";
  if (datos) pintar();
  if (!datos || Date.now() - ultimaCarga > 20_000) cargar();
  if (!iniciado) {
    iniciado = true;
    setInterval(() => {                         // cada 60 s mientras se ve (los datos llegan cada 10 min)
      if (document.hidden) return;
      if (document.body.classList.contains("en-focos") && !document.body.classList.contains("en-menu")) { if (modo !== "rango" || rango?.hasta >= datos?.hoy) cargar(); }
      else if (document.body.classList.contains("en-menu")) window.pintarMenuFocos();
    }, 60_000);
  }
};
})();
