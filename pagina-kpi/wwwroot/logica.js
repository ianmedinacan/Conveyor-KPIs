/* Máquinas por lógica (copia de la Groover 1 sin focos): tarjeta en el menú y 3 pestañas: Estados, Comparar con los
   focos y Tags. Pide /api/logica/<clave> (trae la opción 1, la opción 2, los tags y la comparación) y lo dibuja.
   Mismo dibujo que focos.js (las mismas clases fo-*), con sus propios estados. Usa $, pedir, config, puede,
   diaCorto, esNum, nf1, iso y sumarDias de app.js. */
(() => {
"use strict";

const EST = {
  run:   { t: "Corriendo",          tc: "Corriendo",         ic: "▶" },
  apag:  { t: "Apagada",            tc: "Apagada",           ic: "■" },
  falla: { t: "En falla",           tc: "En falla",          ic: "!" },
  uso:   { t: "Encendida sin uso",  tc: "Encendida sin uso", ic: "–" },
  sin:   { t: "Sin registro",       tc: "Sin registro",      ic: "?" },
  setup: { t: "Set up (amarillo)",  tc: "Set up",            ic: "⚙" },   // solo en los focos (comparación)
};
const ORDEN = ["run", "apag", "falla", "uso", "sin"];
const TURNOS = { 1: "07:00–16:30", 2: "16:30–01:00", 3: "01:00–07:00" };
const FOCO = { run: "Verde", uso: "Apagados", falla: "Rojo", setup: "Amarillo", sin: "Sin dato" };
const NOMBRE_TAG = { bomba_hidraulica: "bomba", ciclo_activo: "ciclo", esperando_pieza: "espera pieza", falla_general: "falla general",
  salida_llena: "salida llena", seguridad_ok: "seguridad OK", alm_bomba: "alarma bomba", alm_alineacion: "alarma alineación", alm_guias: "alarma guías", paso_actual: "paso" };

const maquinas = () => (config.maquinasLogica || []);
window.esLogica = (clave) => maquinas().some((m) => m.clave === clave);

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
const conDato = (seg) => total(seg) - (seg?.sin || 0);
const sw = (k) => el("span", "sw st-" + k);
const esc = (s) => String(s ?? "").replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);
function sumar(lista) {
  const r = { seg: {}, veces: {}, fallaMaxSeg: 0 };
  for (const k of ORDEN) { r.seg[k] = 0; r.veces[k] = 0; }
  for (const x of lista) {
    if (!x) continue;
    for (const k of ORDEN) { r.seg[k] += x.seg?.[k] || 0; r.veces[k] += x.veces?.[k] || 0; }
    r.fallaMaxSeg = Math.max(r.fallaMaxSeg, x.fallaMaxSeg || 0);
  }
  return r;
}

// ---------- tooltip (el mismo de focos.js)
const tip = $("fo-tip");
function verTip(e, titulo, filas, pie) {
  tip.replaceChildren(el("b", null, titulo));
  for (const [k, txt, nom] of filas) { const d = el("div"); d.append(sw(k), el("span", null, nom || EST[k].t), el("span", null, txt)); tip.append(d); }
  if (pie) tip.append(el("div", "nota", pie));
  tip.hidden = false;
  const x = Math.min(e.clientX + 14, innerWidth - tip.offsetWidth - 8), y = Math.min(e.clientY + 14, innerHeight - tip.offsetHeight - 8);
  tip.style.left = x + "px"; tip.style.top = y + "px";
}
const ocultarTip = () => (tip.hidden = true);
function conTip(nodo, fn) { nodo.addEventListener("mousemove", (e) => fn(e)); nodo.addEventListener("mouseleave", ocultarTip); }

// ---------- dona (SVG)
function dona(seg, r, grosor, centro, sub) {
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
  for (const k of ORDEN) L.append(sw(k), el("span", null, EST[k].t), el("span", "v", fmt(seg[k] || 0)), el("span", "p", t ? pc((seg[k] || 0) / t) : "–"));
  return L;
}
function leyendaHoriz(id, claves, conFuturo) {
  const L = $(id); L.replaceChildren();
  for (const [k, t] of claves) { const s = el("span"); s.append(sw(k), t); L.append(s); }
  if (conFuturo) { const s = el("span"), f = el("span", "sw fut"); s.append(f, "aún no pasa / aún no llega"); L.append(s); }
}
const LEY = ORDEN.map((k) => [k, EST[k].t]);

// ---------- estado de la pantalla
let maq = null, modo = "hoy", rango = null, crudo = null, ultimaCarga = 0, op = "op1", pest = "est";
const resumenes = {};
const datosOp = () => (crudo ? { ...crudo, ...(crudo[op] || crudo.op1) } : null);

async function cargar() {
  if (!maq) return;
  const q = modo === "rango" && rango ? `?desde=${rango.desde}&hasta=${rango.hasta}` : "";
  ultimaCarga = Date.now();
  try {
    const d = await pedir(`/api/logica/${maq}${q}`);
    if (!q) { d._t = Date.now(); resumenes[maq] = d; }
    crudo = d; $("lo-error").hidden = true;
    pintar();
  } catch (e) {
    $("lo-error").hidden = false; $("lo-error").textContent = "No se pudo leer el estado de la máquina: " + e.message;
  }
}

function pintarColector(d) {
  const c = d.colector || {}, pill = $("lo-colector"), caido = c.caido !== false;
  pill.className = "pill " + (caido ? "mal" : c.estado === "OK" ? "ok" : "mal");
  pill.lastElementChild.textContent = !c.estado ? "Sin colector" : caido ? `Colector sin latir hace ${fmt(c.segundosSinLatido || 0)}` : `Colector ${c.estado}`;
  const dd = $("lo-datos"); dd.replaceChildren();
  if (c.ultimoEnvio) {
    const min = Math.max(0, Math.floor((d.ahora - c.ultimoEnvio) / 60000));
    dd.append("Datos de telemetría hasta ", el("b", null, hhmm(c.ultimoEnvio)), ` (último lote hace ${min < 1 ? "menos de 1 min" : fmt(min * 60)})`);
    dd.title = "El colector manda los datos por lotes: el estado de ahora puede ir unos minutos atrás.";
  }
}

function seleccion(datos) {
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
  if (!crudo) return;
  const d = datosOp();
  $("lo-titulo").textContent = `Estados de la ${d.maquina.nombre}`;
  pintarColector(d);
  // lógica: la opción 2 solo si hay número de paso
  for (const b of document.querySelectorAll("#lo-op [data-op]")) {
    const no = b.dataset.op === "op2" && !crudo.hayPaso;
    b.disabled = no; b.title = no ? "Falta el tag con código paso_actual en telemetria.tags" : "";
    b.setAttribute("aria-pressed", String(b.dataset.op === op));
  }
  if (op === "op2" && !crudo.hayPaso) { op = "op1"; return pintar(); }
  const S = seleccion(d);
  $("lo-periodo").textContent = modo === "rango" ? `${S.nDias} día${S.nDias === 1 ? "" : "s"} de producción (07:00 a 07:00)` : `Día de producción ${diaCorto(d.hoy)}, de 07:00 a 07:00 · en curso`;
  ["lo-desde", "lo-hasta", "lo-ver", "lo-7"].forEach((id) => ($(id).disabled = modo !== "rango"));
  if (modo !== "rango" || !rango) { const dias = d.dias || []; if (dias.length) { $("lo-desde").value = dias[0].dia; $("lo-hasta").value = dias[dias.length - 1].dia; } }
  $("lo-desde").max = $("lo-hasta").max = d.hoy;
  const faltan = (d.tags || []).filter((t) => !t.encontrado && !t.opcional).map((t) => t.codigo);
  const aviso = $("lo-aviso");
  aviso.hidden = !faltan.length;
  aviso.textContent = faltan.length ? `Faltan en telemetria.tags (máquina ${d.maquina.maquinaId}, por su código): ${faltan.join(", ")}. Mientras falten, esas reglas no se cumplen. Revisa la pestaña Tags.` : "";
  for (const b of document.querySelectorAll("#vista-logica [data-lo]")) b.setAttribute("aria-selected", String(b.dataset.lo === pest));
  for (const p of ["est", "cmp", "tags"]) $("lo-p-" + p).hidden = p !== pest;
  if (pest === "est") pintarEstados(d, S);
  if (pest === "cmp") pintarComparar(crudo);
  if (pest === "tags") pintarTags(crudo);
}

// ---------- pestaña Estados
function pintarEstados(d, S) {
  const ahora = resumenes[maq]?.op1 ? { ...resumenes[maq], ...(resumenes[maq][op] || resumenes[maq].op1) } : d;
  pintarAhora(ahora);
  pintarTiles(S.tot, modo === "rango" ? null : S.titulo);
  $("lo-pastel-nota").textContent = S.titulo;
  const T = total(S.tot.seg);
  $("lo-pastel").replaceChildren(dona(S.tot.seg, 120, 34, T ? pc(S.tot.seg.run / T) : "–", "corriendo"), leyenda(S.tot.seg));
  $("lo-turnos-nota").textContent = modo === "rango" ? "Suma de cada turno en los días del rango" : "Turnos del día de producción de hoy";
  const ct = $("lo-turnos"); ct.replaceChildren();
  for (const t of S.turnos) {
    const tt = total(t.r.seg), caja = el("div", "fo-turno" + (S.actual === t.n && modo !== "rango" ? " actual" : ""));
    const estado = modo === "rango" ? "" : d.ahora < t.ini ? " · aún no empieza" : d.ahora < t.fin ? " · en curso" : "";
    caja.append(el("h4", null, `Turno ${t.n}`), el("p", "nota", TURNOS[t.n] + estado), dona(t.r.seg, 62, 16, tt ? pc(t.r.seg.run / tt) : "–", "corriendo"));
    const mini = el("div", "mini");
    mini.append(`Apagada ${fmt(t.r.seg.apag)} · Falla ${fmt(t.r.seg.falla)}`, el("br"), `Sin uso ${fmt(t.r.seg.uso)}` + (t.r.seg.sin ? ` · Sin registro ${fmt(t.r.seg.sin)}` : ""));
    caja.append(mini); ct.append(caja);
  }
  pintarLineas(d);
  pintarHistorico(d);
}

/** El "por qué" del estado de ahora, con el valor de cada tag (mismo orden de las reglas). */
function porque(d, estado) {
  const P = d.porque; if (!P) return "";
  const v = P.valores || {}, x = (c) => (c in v ? (v[c] == null ? "sin dato" : String(v[c])) : "no está");
  const r = [];
  r.push(P.comunicacion ? (P.latidoOk ? "latido cambiando ✓" : `latido sin cambiar más de ${crudo.ajustes.segLatido} s`) : "sin comunicación (heartbeat vacío)");
  if (d.hayFallaGeneral) r.push(`falla general = ${x("falla_general")}`);
  else r.push(`seguridad OK = ${x("seguridad_ok")} · alarmas = ${["alm_bomba", "alm_alineacion", "alm_guias"].map(x).join("/")}`);
  r.push(`bomba = ${x("bomba_hidraulica")}`);
  if (op === "op2") r.push(`paso = ${x("paso_actual")}${(crudo.ajustes.pasosEspera || []).length ? ` (espera: ${crudo.ajustes.pasosEspera.join(", ")})` : ""}`);
  else r.push(`ciclo = ${x("ciclo_activo")} · espera pieza = ${x("esperando_pieza")}`);
  if ("salida_llena" in v) r.push(`salida llena = ${x("salida_llena")}`);
  const f = d.focosAhora ? ` Los focos dicen: <b>${esc(FOCO[d.focosAhora] || d.focosAhora)}</b>.` : "";
  return `<b>Por qué:</b> ${r.map(esc).join(" · ")} → <b>${esc(EST[estado]?.t || estado)}</b>.${f}`;
}
function pintarAhora(d) {
  const A = $("lo-ahora"); A.replaceChildren();
  const a = d.actual, caido = d.colector?.caido !== false;
  if (!a) { A.className = "fo-ahora e-sin"; A.append(el("span", "nota", "Todavía no hay datos de esta máquina.")); return; }
  A.className = "fo-ahora e-" + a.estado;
  const ic = el("span", "fo-ico st-" + a.estado, EST[a.estado].ic); ic.setAttribute("aria-hidden", "true");
  const txt = el("div");
  const desde = a.desdeAntes ? `desde antes de las ${hhmm(a.desde)}` : `desde las ${hhmm(a.desde)} (hace ${fmt((a.hasta - a.desde) / 1000)})`;
  txt.append(el("div", "grande", EST[a.estado].t), el("p", "nota", desde + (caido ? "" : ` · datos hasta las ${hhmm(a.hasta)}`)));
  A.append(ic, txt);
  if (a.anterior) A.append(el("span", "nota antes", `Antes: ${EST[a.anterior.estado].t.toLowerCase()} ${fmt((a.anterior.fin - a.anterior.ini) / 1000)} (${hhmm(a.anterior.ini)}–${hhmm(a.anterior.fin)})`));
  const pq = el("div", "lo-porque"); pq.innerHTML = porque(d, a.estado); if (pq.innerHTML) A.append(pq);
}

function pintarTiles(r, titulo) {
  const T = total(r.seg), CD = conDato(r.seg), C = $("lo-tiles"); C.replaceChildren();
  const veces = (n) => `${n} ${n === 1 ? "vez" : "veces"}`;
  const sub = {
    run: `${pc(r.seg.run / T)} del tiempo medido` + (r.seg.sin && CD ? ` · ${pc(r.seg.run / CD)} del tiempo con registro` : ""),
    apag: `${pc(r.seg.apag / T)} · ${veces(r.veces.apag)}`,
    falla: `${pc(r.seg.falla / T)} · ${r.veces.falla} falla${r.veces.falla === 1 ? "" : "s"}` + (r.fallaMaxSeg ? ` · la más larga ${fmt(r.fallaMaxSeg)}` : ""),
    uso: `${pc(r.seg.uso / T)} · ${veces(r.veces.uso)}`,
    sin: `${pc(r.seg.sin / T)} · huecos de más de ${crudo?.ajustes?.segMax ?? 5} s sin lecturas`,
  };
  for (const k of ORDEN) {
    const t = el("div", "tile"), lab = el("span", "t-label"); lab.append(sw(k), EST[k].tc);
    const barra = el("div", "barrita"), i = el("i", "st-" + k);
    i.style.width = (T ? (100 * (r.seg[k] || 0)) / T : 0) + "%"; barra.append(i);
    t.append(lab, el("span", "t-valor", fmt(r.seg[k] || 0)), el("span", "t-sub", T ? sub[k] : "sin datos en el periodo"), barra);
    C.append(t);
  }
  const t = el("div", "tile");
  t.append(el("span", "t-label", "Tiempo medido"), el("span", "t-valor", fmt(T)),
           el("span", "t-sub", (r.seg.sin ? `${fmt(CD)} con registro · ` : "") + (titulo ? "lo que aún no pasa no cuenta" : "suma de los días del rango")));
  C.append(t);
}

const EJE = ["07:00", "09:00", "11:00", "13:00", "15:00", "17:00", "19:00", "21:00", "23:00", "01:00", "03:00", "05:00", "07:00"];
function filaGantt(etiqueta, L, tramos, hasta, nombres) {
  const fila = el("div", "fila"), pista = el("div", "pista"), largo = L.fin - L.ini;
  fila.append(el("span", "nota", etiqueta));
  for (const [a, b, k] of tramos || []) {
    const s = el("div", "seg st-" + k); s.style.left = (100 * (a - L.ini)) / largo + "%"; s.style.width = (100 * (b - a)) / largo + "%";
    conTip(s, (e) => verTip(e, `${diaCorto(L.dia)} · ${hhmm(a)}–${hhmm(b)}`, [[k, fmt((b - a) / 1000), nombres?.[k]]]));
    pista.append(s);
  }
  if (hasta < L.fin) { const f = el("div", "futuro"); f.style.left = (100 * (Math.max(hasta, L.ini) - L.ini)) / largo + "%"; pista.append(f); }
  fila.append(pista); return fila;
}
function eje(G) { const e = el("div", "eje"), m = el("div"); EJE.forEach((x) => m.append(el("span", null, x))); e.append(el("span"), m); G.append(e); }
function pintarLineas(d) {
  const G = $("lo-gantt"); G.replaceChildren();
  const lineas = modo === "rango" ? d.lineas : d.lineas.slice(0, 2), hasta = d.hastaDatos ?? d.ahora;
  for (const L of lineas) G.append(filaGantt(L.dia === d.hoy ? `${diaCorto(L.dia)} (hoy)` : diaCorto(L.dia), L, L.tramos, hasta));
  eje(G);
  leyendaHoriz("lo-ley-g", LEY, true);
}

function pintarHistorico(d) {
  const H = $("lo-hist"); H.replaceChildren();
  const dias = d.dias || [];
  const ejey = el("div", "ejey"); ["24 h", "20 h", "16 h", "12 h", "8 h", "4 h", "0"].forEach((x) => ejey.append(el("span", null, x)));
  const area = el("div", "area"), ejex = el("div", "ejex");
  const hueco = dias.length > 40 ? 2 : dias.length > 15 ? 6 : 14;
  H.style.setProperty("--hueco", hueco + "px");
  const cada = Math.ceil(dias.length / 16);
  dias.forEach((x, i) => {
    const col = el("div", "col");
    for (const k of ORDEN) { const v = x.total.seg[k] || 0; if (!v) continue; const b = el("i", "st-" + k); b.style.height = `calc(${(100 * v) / 86400}% - 2px)`; col.append(b); }
    const T = total(x.total.seg);
    conTip(col, (e) => verTip(e, `${diaCorto(x.dia)}${x.dia === d.hoy ? " (hoy, hasta el último dato)" : ""}`,
      ORDEN.map((k) => [k, `${fmt(x.total.seg[k] || 0)} · ${T ? pc((x.total.seg[k] || 0) / T) : "–"}`]),
      `${x.total.veces.falla} falla${x.total.veces.falla === 1 ? "" : "s"}` + (x.total.fallaMaxSeg ? ` · la más larga ${fmt(x.total.fallaMaxSeg)}` : "")));
    area.append(col);
    ejex.append(el("span", null, i % cada === 0 ? (dias.length > 10 ? x.dia.slice(8, 10) + "/" + x.dia.slice(5, 7) : diaCorto(x.dia)) : ""));
  });
  H.append(ejey, area, ejex);
  leyendaHoriz("lo-ley-h", LEY, false);
  const tb = $("lo-tabla");
  tb.innerHTML = `<thead><tr>${["Día", "Corriendo", "Apagada", "En falla", "Sin uso", "Sin registro", "% corriendo", "Fallas"].map((h, i) => `<th${i ? ' class="num"' : ""}>${h}</th>`).join("")}</tr></thead><tbody>` +
    dias.map((x) => { const T = total(x.total.seg), s = x.total.seg;
      return `<tr><td>${diaCorto(x.dia)}</td>${[fmt(s.run), fmt(s.apag), fmt(s.falla), fmt(s.uso), fmt(s.sin), T ? pc(s.run / T) : "–", x.total.veces.falla].map((v) => `<td class="num">${v}</td>`).join("")}</tr>`; }).join("") + "</tbody>";
}

// ---------- pestaña Comparar con los focos
const clasePct = (p) => (p == null ? "nota" : p >= 93 ? "lo-ok" : p >= 85 ? "lo-amb" : "lo-mal");
const txtPct = (x) => (!x || x.coincidePct == null ? "–" : `${nf1.format(x.coincidePct).replace(/[.,]0$/, "")} %`);
function pintarComparar(d) {
  const C = d.comparar, caja = $("lo-cmp");
  if (!C) { caja.innerHTML = `<p class="nota">Esta máquina no tiene una máquina de focos para comparar.</p>`; return; }
  const nombres = { run: "Corriendo / verde", uso: "Sin uso / focos apagados", falla: "En falla / rojo", setup: "Set up / amarillo", sin: "Sin dato" };
  const hasta = d.hastaDatos ?? d.ahora;
  // líneas de tiempo: focos, opción 1, opción 2
  const G = $("lo-cmp-gantt"); G.replaceChildren();
  const lineas = modo === "rango" ? C.lineas : C.lineas.slice(0, 1);
  for (const L of lineas) {
    G.append(el("div", "lo-cmp-dia", L.dia === d.hoy ? `${diaCorto(L.dia)} (hoy)` : diaCorto(L.dia)));
    G.append(filaGantt("Focos", L, L.focos, hasta, nombres), filaGantt("Opción 1", L, L.op1, hasta));
    if (L.op2) G.append(filaGantt("Opción 2", L, L.op2, hasta));
  }
  eje(G);
  leyendaHoriz("lo-cmp-ley", [["run", "Corriendo / verde"], ["uso", "Sin uso / focos apagados"], ["falla", "En falla / rojo"], ["apag", "Apagada (solo la lógica)"],
    ["setup", "Set up / amarillo (solo los focos)"], ["sin", "Sin registro / sin dato"]], true);
  $("lo-cmp-aviso").textContent = C.focos.encontrados ? "" : `No se encontraron los 3 focos de ${C.focos.nombre}: la comparación sale incompleta.`;
  // coincidencia por día
  const dias = [...C.dias].reverse();
  $("lo-cmp-tb").innerHTML = dias.map((x) => `<tr><td>${diaCorto(x.dia)}${x.dia === d.hoy ? " (hoy)" : ""}</td>
      <td class="num ${clasePct(x.op1?.coincidePct)}">${txtPct(x.op1)}</td><td class="num ${clasePct(x.op2?.coincidePct)}">${d.hayPaso ? txtPct(x.op2) : "–"}</td>
      <td class="num">${fmt(x.op1?.comparableSeg)}</td><td class="num">${x.setupSeg ? fmt(x.setupSeg) : "–"}</td></tr>`).join("") +
    (dias.length > 1 ? `<tr class="lo-tot"><td>Periodo</td><td class="num ${clasePct(C.total.op1?.coincidePct)}">${txtPct(C.total.op1)}</td>
      <td class="num ${clasePct(C.total.op2?.coincidePct)}">${d.hayPaso ? txtPct(C.total.op2) : "–"}</td><td class="num">${fmt(C.total.op1?.comparableSeg)}</td><td class="num">${C.total.setupSeg ? fmt(C.total.setupSeg) : "–"}</td></tr>` : "");
  // en qué se confunde (la opción escogida)
  const M = (op === "op2" ? C.matriz.op2 : C.matriz.op1) || {};
  $("lo-cmp-mx-tit").textContent = `¿En qué se confunde? · ${op === "op2" ? "Opción 2" : "Opción 1"}`;
  const cols = ["run", "uso", "falla", "apag", "sin"];
  $("lo-cmp-mx").innerHTML = `<thead><tr><th>Focos ↓ · lógica →</th>${cols.map((c) => `<th class="num">${EST[c].tc}</th>`).join("")}</tr></thead><tbody>` +
    ["run", "uso", "falla", "setup", "sin"].map((f) => `<tr><th>${FOCO[f]}</th>${cols.map((c) => {
      const v = M[f]?.[c] || 0;
      const cls = !v ? "" : c === "sin" || f === "sin" || f === "setup" ? "lo-c" : (f === "run" && c === "run") || (f === "uso" && (c === "uso" || c === "apag")) || (f === "falla" && c === "falla") ? "lo-d" : "lo-x";
      return `<td class="num ${cls}">${v ? fmt(v) : "0"}</td>`; }).join("")}</tr>`).join("") + "</tbody>";
  // diferencias más largas
  const tagsTxt = (t) => !t ? "–" : [t.comunicacion ? (t.latidoOk ? "" : "latido detenido") : "sin comunicación",
    ...Object.entries(t.valores || {}).map(([k, v]) => `${NOMBRE_TAG[k] || k}=${v == null ? "–" : v}`)].filter(Boolean).join(" · ");
  const est = (k) => (k ? `<span class="lo-est"><i class="sw st-${k}"></i>${EST[k]?.tc || k}</span>` : "–");
  $("lo-cmp-dif").innerHTML = !C.diferencias.length ? `<tr><td colspan="5" class="vacio">Sin diferencias de 10 s o más en el periodo.</td></tr>`
    : C.diferencias.map((x) => `<tr><td>${modo === "rango" ? diaCorto(isoDia(x.ini)) + " " : ""}${hhmm(x.ini)}–${hhmm(x.fin)}<span class="pv-sub">${fmt((x.fin - x.ini) / 1000)}</span></td>
        <td>${FOCO[x.focos] || x.focos}</td><td class="${malCmp(x.focos, x.op1) ? "lo-mal" : ""}">${est(x.op1)}</td><td class="${malCmp(x.focos, x.op2) ? "lo-mal" : ""}">${d.hayPaso ? est(x.op2) : "–"}</td>
        <td class="lo-tags-txt">${esc(tagsTxt(x.tags))}</td></tr>`).join("");
}
const malCmp = (f, x) => !!x && ["run", "uso", "falla"].includes(f) && ["run", "uso", "falla", "apag"].includes(x) &&
  !((f === "run" && x === "run") || (f === "uso" && (x === "uso" || x === "apag")) || (f === "falla" && x === "falla"));
const isoDia = (ms) => { const f = new Date(ms - 7 * 3600e3); return `${f.getFullYear()}-${String(f.getMonth() + 1).padStart(2, "0")}-${String(f.getDate()).padStart(2, "0")}`; };

// ---------- pestaña Tags
function pintarTags(d) {
  const ahora = d.ahora;
  $("lo-tags-tb").innerHTML = (d.tags || []).map((t) => {
    const ult = t.ultimaMs ? `${t.ultimoValor == null ? "vacío" : nf1.format(t.ultimoValor).replace(/[.,]0$/, "")}<span class="pv-sub">hace ${fmt(Math.max(0, (ahora - t.ultimaMs) / 1000))}</span>` : "–";
    const mal = !t.encontrado ? !t.opcional : t.lecturasHora === 0 && !t.ultimaMs;
    return `<tr class="${mal ? "lo-fila-mal" : ""}"><td><code>${esc(t.codigo)}</code>${t.opcional ? '<span class="pv-sub">opcional</span>' : ""}</td>
      <td>${t.encontrado ? esc(t.tag) : `<span class="${t.opcional ? "nota" : "lo-mal"}">no está dado de alta</span>`}</td><td>${esc(t.paraQue)}</td><td>${t.opcion}</td>
      <td>${ult}</td><td class="num">${t.encontrado ? Number(t.lecturasHora).toLocaleString("es-MX") : "–"}</td></tr>`;
  }).join("");
  const sinLect = (d.tags || []).filter((t) => t.encontrado && !t.ultimaMs).map((t) => t.codigo);
  $("lo-tags-nota").textContent = sinLect.length ? `Sin lecturas en 3 días: ${sinLect.join(", ")}. Revisa el nombre en Studio 5000 (de un AOI solo se leen los parámetros con External Access) o reinicia el colector.` : "";
  // ajustes
  const A = d.ajustes || {}, edita = !!config.perfil?.admin, pide = !!config.requiereClave;
  $("lo-a-lat").value = A.segLatido ?? 5; $("lo-a-max").value = A.segMax ?? 5;
  $("lo-a-pasos").value = (A.pasosEspera || []).join(", ");
  $("lo-a-resp").checked = !!A.fallaIncluyeRespaldo; $("lo-a-sal").checked = A.salidaLlenaSinUso !== false;
  for (const id of ["lo-a-lat", "lo-a-max", "lo-a-pasos", "lo-a-resp", "lo-a-sal", "lo-a-guardar"]) $(id).disabled = !edita;
  $("lo-a-solo").hidden = edita; $("lo-a-clave-l").hidden = !(edita && pide);
}
async function guardarAjustes(ev) {
  ev.preventDefault();
  const e = $("lo-a-error"); e.hidden = true;
  const pasos = $("lo-a-pasos").value.split(/[\s,;]+/).filter(Boolean).map(Number);
  if (pasos.some((p) => !Number.isInteger(p) || p <= 0)) { e.hidden = false; e.textContent = "Los pasos de espera son números enteros positivos, separados por coma."; return; }
  const cuerpo = { segLatido: Number($("lo-a-lat").value), segMax: Number($("lo-a-max").value), pasosEspera: pasos,
    fallaIncluyeRespaldo: $("lo-a-resp").checked, salidaLlenaSinUso: $("lo-a-sal").checked, clave: $("lo-a-clave").value };
  $("lo-a-guardar").disabled = true;
  try {
    let r; try { r = await fetch(`/api/logica/${maq}/ajustes`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(cuerpo) }); }
    catch { throw new Error("No hay conexión con la página."); }
    let d = null; try { d = await r.json(); } catch { /* sin cuerpo */ }
    if (!r.ok) throw new Error(d?.error || `Error ${r.status}`);
    $("lo-a-ok").hidden = false; setTimeout(() => ($("lo-a-ok").hidden = true), 4000);
    delete resumenes[maq]; await cargar();
  } catch (x) { e.hidden = false; e.textContent = x.message; }
  finally { $("lo-a-guardar").disabled = false; }
}

// ---------- controles
document.querySelectorAll(".lo-ctl [data-modo]").forEach((b) => (b.onclick = () => {
  modo = b.dataset.modo;
  document.querySelectorAll(".lo-ctl [data-modo]").forEach((x) => x.setAttribute("aria-pressed", String(x === b)));
  if (modo === "rango") { rango = { desde: $("lo-desde").value, hasta: $("lo-hasta").value }; cargar(); }
  else if (resumenes[maq]?.op1) { crudo = resumenes[maq]; pintar(); if (Date.now() - ultimaCarga > 30_000) cargar(); }
  else cargar();
}));
document.querySelectorAll("#lo-op [data-op]").forEach((b) => (b.onclick = () => { op = b.dataset.op; pintar(); }));
document.querySelectorAll("#vista-logica [data-lo]").forEach((b) => (b.onclick = () => { pest = b.dataset.lo; pintar(); }));
$("lo-ver").onclick = () => {
  const a = $("lo-desde").value, b = $("lo-hasta").value;
  if (!a || !b) return;
  rango = a <= b ? { desde: a, hasta: b } : { desde: b, hasta: a };
  cargar();
};
$("lo-7").onclick = () => { const h = crudo?.hoy || iso(new Date()); $("lo-desde").value = sumarDias(h, -6); $("lo-hasta").value = h; $("lo-ver").onclick(); };
$("lo-a-form").onsubmit = guardarAjustes;
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => pintar());

// ---------- menú de máquinas: una tarjeta por máquina por lógica (opción 1)
async function resumen(clave) {
  try { const d = await pedir(`/api/logica/${clave}`); d._t = Date.now(); resumenes[clave] = d; pintarTarjeta(clave); }
  catch (e) { const c = $("maq-" + clave); if (c) { c.querySelector(".pill").className = "pill gris"; c.querySelector(".pill span:last-child").textContent = "Sin datos"; c.title = e.message; } }
}
function pintarTarjeta(clave) {
  const c = $("maq-" + clave), D = resumenes[clave]; if (!c || !D?.op1) return;
  const d = D.op1, hoy = (d.dias || []).find((x) => x.dia === D.hoy), r = hoy?.total, T = total(r?.seg), a = d.actual;
  const pill = c.querySelector(".pill");
  pill.className = "pill"; pill.style.background = a ? `color-mix(in srgb, var(--st-${a.estado}) 16%, transparent)` : "";
  pill.querySelector(".d").className = "d st-" + (a?.estado || "sin");
  pill.querySelector("span:last-child").textContent = a ? EST[a.estado].tc + (a.desdeAntes ? "" : ` · desde ${hhmm(a.desde)}`) : "Sin datos";
  c.querySelector("[data-v=run]").textContent = T ? pc(r.seg.run / T) : "–";
  c.querySelector("[data-v=falla]").textContent = r ? fmt(r.seg.falla) : "–";
  const k = D.comparar?.total?.op1?.coincidePct;
  c.querySelector("[data-v=coinc]").textContent = k == null ? "–" : `${nf1.format(k).replace(/[.,]0$/, "")} %`;
}
window.pintarMenuLogica = () => {
  const grid = $("maq-grid");
  for (const m of maquinas()) {
    let c = $("maq-" + m.clave);
    if (!puede(m.clave)) { c?.remove(); continue; }
    if (!c) {
      c = el("a", "maq-card"); c.id = "maq-" + m.clave;
      const cab = el("div", "maq-card-cab"), izq = el("div"), h = el("h2", null, m.nombre);
      h.append(el("span", "lo-prueba", "prueba"));
      izq.append(h, el("div", "nota", m.descripcion || ""));
      const pill = el("span", "pill gris"); pill.append(el("span", "d"), el("span", null, "Cargando…"));
      cab.append(izq, pill);
      const mini = el("div", "maq-mini");
      for (const [k, sub] of [["run", "corriendo hoy"], ["falla", "en falla hoy"], ["coinc", "igual que los focos (7 días)"]]) {
        const b = el("div"), v = el("b", null, "–"); v.dataset.v = k; b.append(v, el("span", null, sub)); mini.append(b);
      }
      const dl = el("dl", "maq-secc"); dl.append(el("dt", null, "Máquina"), el("dd", null, "Estados · Comparar con los focos · Tags"));
      c.append(cab, mini, dl, el("span", "btn maq-entrar", "Entrar →"));
      c.onclick = (e) => { e.preventDefault(); window.entrarMaquina(m.clave, true); };
      const focos = $("maq-" + m.focos);                    // junto a su máquina de focos
      if (focos && focos.parentElement === grid) focos.after(c); else grid.append(c);
    }
    c.href = hashDePestana(m.clave, false);
    pintarTarjeta(m.clave);
    if (Date.now() - (resumenes[m.clave]?._t || 0) > 55_000) { resumenes[m.clave] = { ...(resumenes[m.clave] || {}), _t: Date.now() }; resumen(m.clave); }
  }
};

// ---------- abrir una máquina (lo llama app.js)
let iniciado = false;
window.mostrarLogica = (clave) => {
  const m = maquinas().find((x) => x.clave === clave); if (!m) return;
  if (maq !== clave) { maq = clave; modo = "hoy"; rango = null; crudo = resumenes[clave]?.op1 ? resumenes[clave] : null;
    document.querySelectorAll(".lo-ctl [data-modo]").forEach((x) => x.setAttribute("aria-pressed", String(x.dataset.modo === "hoy"))); }
  $("maq-nombre").textContent = m.nombre;
  $("maq-sub").textContent = "Estado con los tags del PLC, sin los focos (prueba)";
  if (crudo) pintar();
  if (!crudo || Date.now() - ultimaCarga > 20_000) cargar();
  if (!iniciado) {
    iniciado = true;
    setInterval(() => {                         // cada 60 s mientras se ve (los datos llegan cada 10 min)
      if (document.hidden) return;
      if (document.body.classList.contains("en-logica") && !document.body.classList.contains("en-menu")) { if (modo !== "rango" || rango?.hasta >= crudo?.hoy) cargar(); }
      else if (document.body.classList.contains("en-menu")) window.pintarMenuLogica();
    }, 60_000);
  }
};
})();
