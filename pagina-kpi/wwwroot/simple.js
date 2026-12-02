/* Mantenimiento > Phoenix > Tendencias: VISTA SIMPLE (la que se ve siempre).
   Arriba lo urgente (aviso, indicadores de la línea, una tabla con un renglón por motor) y abajo la ficha del motor
   escogido con 3 pestañas: Corriente y predicción (con «Desde un cambio»), Picos y variabilidad, y Cambios.
   No calcula nada nuevo de la predicción: usa los cálculos de tendencias.js (window.TendVista) y de picos.js
   (window.Picos), y MUEVE sus paneles (detalle, picos, efecto, bitácora) dentro de la ficha. «Vista completa»
   los regresa a su lugar de antes. La dirección (#t=tendmaq&m=…&f=…&c=…) recuerda el motor, la pestaña y el cambio. */
(() => {
"use strict";

const $ = (id) => document.getElementById(id);
const css = (n) => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
const esNum = (v) => v !== null && v !== undefined && v !== "" && !isNaN(v);
const T = () => window.TendVista;
const P = () => window.Picos;
const LOC = "es-MX";
const num = (v, d = 1) => T().num(v, d), signo = (v, d = 1) => T().signo(v, d), esc = (s) => T().esc(s);
const dc = (s) => s.slice(8, 10) + "/" + s.slice(5, 7);
const MIN_ESCALA = 0.25;            // minigráfica: al menos ±0.25 A, para que el ruido no parezca subida

// ---------- estado
const S = { simple: true, sel: null, f: "corr", desde: false, cambio: null, bit: false, hashLeido: false, filas: [] };
const graf = {};

// Paneles de la vista de antes que la ficha usa (se mueven y se regresan a su lugar)
const MOVIBLES = [["tm-det", "ts-det-caja"], ["pv-det", "ts-picos-caja"], ["tm-efecto", "ts-efecto-caja"], ["tm-bit", "ts-bit"]];
const lugares = {};
function mover(simple) {
  for (const [id, destino] of MOVIBLES) {
    const el = $(id); if (!el) continue;
    if (!lugares[id]) { lugares[id] = document.createComment("lugar de " + id); el.before(lugares[id]); }
    if (simple) $(destino).append(el); else lugares[id].after(el);
  }
}

// ---------- dirección (#t=tendmaq&m=Corriente_Motor_3&f=camb&c=a4), conservando la clave del perfil (p=)
function leerHash(inicial) {
  const h = (inicial ? window.HASH_INICIAL ?? location.hash : location.hash).slice(1);
  return h.includes("=") ? new URLSearchParams(h) : new URLSearchParams(h ? "t=" + h : "");
}
function escribirHash() {
  if ($("tab-tendmaq").hidden) return;
  const q = leerHash(); q.set("t", "tendmaq");
  const def = S.sel ? T().V.defs[S.sel] : null;
  if (def) q.set("m", def.motor ? def.motor.codigo : def.k); else q.delete("m");
  if (def?.motor && S.f !== "corr") q.set("f", S.f); else q.delete("f");
  if (def?.motor && S.desde && S.cambio) q.set("c", S.cambio); else q.delete("c");
  const nuevo = "#" + q.toString();
  if (nuevo !== location.hash) history.replaceState(null, "", location.pathname + location.search + nuevo);
}

// ---------- reglas de la tabla (mismos números de la pestaña; aquí solo se agrupan)
const kDe = (tr) => { const p = tr.puntos || []; const span = p.length > 1 ? (new Date(p[p.length - 1].dia) - new Date(p[0].dia)) / 864e5 : 0; return p.length > 1 && span > 0 ? span / (p.length - 1) : 1; };
const porSemana = (tr) => tr.m / kDe(tr) * 7;                 // pendiente por día con datos -> por semana de calendario
function semaforo(tr, pr) {
  if (tr.recien || tr.estado === "pocos" || !tr.ajuste) return "g";
  const d = T().diasDe;
  const dRojo = pr ? Math.min(d(pr.rojo), d(pr.bajo)) : Infinity, dAm = pr ? d(pr.amarillo) : Infinity;
  if (dRojo <= 30) return "r";
  if (dAm <= 90 || dRojo <= 90 || tr.estado === "alza") return "a";
  return "v";
}
const ORDEN_SEM = { r: 0, a: 1, g: 2, v: 3 };
function llega(u, umbral, nombre) {
  if (!esNum(umbral)) return { t: "sin umbrales (aprendiendo)", c: "nota" };
  if (!u) return { t: "–" };
  if (u.ya) return { t: `Ya está en ${nombre}`, c: nombre === "amarillo" ? "ts-amb" : "ts-rojo" };
  if (u.nunca) return { t: "No se acerca", c: "nota" };
  if (u.masDeUnAnio) return { t: "más de 1 año" };
  const dd = Math.round(u.dias);
  return { t: dd <= 0 ? "hoy" : dd === 1 ? "~1 día" : `~${dd} días`, s: `≈ ${T().fCorta(u.fecha)}`, c: dd <= 30 ? "ts-rojo" : dd <= 90 ? "ts-amb" : "" };
}
const celda = (x) => `<span class="${x.c || ""}">${x.t}</span>${x.s ? `<span class="pv-sub">${x.s}</span>` : ""}`;
function estadoTxt(tr, def) {
  const j = T().juicioDe(tr, def);
  const base = tr.recien ? "Recién intervenido" : tr.estado === "pocos" ? "Pocos días" : tr.estado === "plana" ? "Estable" : tr.estado === "alza" ? "Sube" : "Baja";
  return { j, html: `<span class="z ${j.z}">${j.ic} ${base}</span>`,
           sub: tr.ajuste && (tr.estado === "alza" || tr.estado === "baja") ? `${signo(porSemana(tr), 2)} A por semana` : tr.estado === "plana" ? "sin tendencia clara" : "" };
}
function variab(codigo) {
  const E = P()?.estado?.(); if (!E) return { html: `<span class="nota">–</span>` };
  if (!E.datos) return { html: `<span class="nota">${E.error ? "sin datos" : "calculando…"}</span>` };
  const a = E.A[codigo]; if (!a) return { html: `<span class="nota">sin días</span>` };
  const val = a.w ? `${num(a.w.mb * 1000, 0)} mA` : "";
  const chip = a.tr.estado === "pocos" ? `<span class="z z-sin">Pocos días</span>` : a.sube ? `<span class="z z-peligro">▲ Sube</span>`
    : a.baja ? `<span class="z z-normal">▼ Baja</span>` : `<span class="z z-sin">Estable</span>`;
  return { html: `${chip}${val ? `<span class="pv-sub">${val}</span>` : ""}`, a, val, chip };
}
function ultimoCambio(codigo) {
  const c = T().cambiosDe(codigo).filter((x) => !x.anulado).sort((a, b) => (a.fecha < b.fecha ? 1 : -1))[0];
  return c || null;
}

// ---------- pintar todo
function pintar() {
  const TV = T(); if (!TV || !TV.datos) return;
  if (!S.hashLeido) leerInicio();
  mover(S.simple);
  $("tab-tendmaq").classList.toggle("modo-simple", S.simple);
  $("ts").hidden = !S.simple; $("ts-volver").hidden = S.simple;
  if (!S.simple) return;
  const V = TV.V;
  const motores = Object.values(V.defs).filter((d) => d.motor);
  S.filas = motores.map((def) => ({ def, tr: V.trs[def.k], pr: V.prs[def.k] })).filter((f) => f.tr)
    .map((f) => ({ ...f, sem: semaforo(f.tr, f.pr) }))
    .sort((a, b) => ORDEN_SEM[a.sem] - ORDEN_SEM[b.sem] || TV.urgencia(a.pr) - TV.urgencia(b.pr) || a.def.t.localeCompare(b.def.t, "es", { numeric: true }));
  pintarBarra(); pintarAviso(); pintarLinea(); pintarTabla();
  cargarHoras();
  if (!S.sel || !V.defs[S.sel]) S.sel = S.filas[0]?.def.k || TV.MANT.map((d) => d.k).find((k) => V.defs[k]) || null;
  pintarFicha(false);
}
function leerInicio() {
  S.hashLeido = true;
  const q = leerHash(true); if (q.get("t") !== "tendmaq") return;
  const m = q.get("m"), V = T().V;
  const def = Object.values(V.defs).find((d) => (d.motor ? d.motor.codigo === m : d.k === m));
  if (def) S.sel = def.k;
  if (["corr", "picos", "camb"].includes(q.get("f")) || (q.get("f") === "plan" && conPlan())) S.f = q.get("f");
  if (q.get("c")) { S.desde = true; S.cambio = q.get("c"); S.f = q.get("f") || "corr"; }
}

function pintarBarra() {
  const B = T().bit || {};
  const n = (B.cambios || []).filter((c) => !c.anulado).length;
  $("ts-bit-btn").textContent = `Bitácora (${n})`;
  $("ts-bit-btn").setAttribute("aria-expanded", String(S.bit));
  $("ts-bit-btn").classList.toggle("on", S.bit);
  $("ts-bit").hidden = !S.bit;
  $("ts-nuevo").hidden = !B.puedeRegistrar;
  pintarMotivos();
}
function pintarAviso() {
  const d = T().diasDe, cerca = S.filas.filter((f) => f.sem === "r");
  const caja = $("ts-aviso");
  if (!S.filas.length) { caja.className = "ts-aviso"; caja.textContent = ""; return; }
  if (!cerca.length) {
    caja.className = "ts-aviso ok";
    caja.textContent = "Ningún motor llega a rojo en los próximos 30 días con la tendencia actual.";
    return;
  }
  caja.className = "ts-aviso mal";
  const txt = (f) => {
    const u = d(f.pr.rojo) <= d(f.pr.bajo) ? f.pr.rojo : f.pr.bajo, nom = u === f.pr.rojo ? "rojo" : "el umbral bajo";
    return u.ya ? `${esc(f.def.t)} (ya está en ${nom})` : `${esc(f.def.t)} (~${Math.round(u.dias)} días, ≈ ${T().fCorta(u.fecha)})`;
  };
  caja.innerHTML = `<b>${cerca.length === 1 ? "1 motor llega" : cerca.length + " motores llegan"} a rojo en 30 días o menos:</b> ${cerca.map(txt).join(" · ")}`;
}
function pintarLinea() {
  const TV = T(), V = TV.V, caja = $("ts-linea"); caja.replaceChildren();
  for (const def of TV.MANT) {
    const tr = V.trs[def.k]; if (!tr) continue;
    const j = TV.juicioDe(tr, def), ult = tr.puntos[tr.n - 1];
    const b = document.createElement("button"); b.type = "button"; b.className = "ts-ind" + (S.sel === def.k ? " sel" : "");
    b.innerHTML = `<span class="l">${esc(def.t)}</span><span class="v">${ult ? TV.texto(def, ult.v) + (def.u ? " " + def.u : "") : "–"}</span><span class="z ${j.z}">${j.ic} ${esc(j.tx)}</span>`;
    b.title = "Ver su gráfica día por día";
    b.onclick = () => escoger(def.k, true);
    caja.append(b);
  }
}
function pintarTabla() {
  const tb = $("ts-tb");
  for (const k of Object.keys(graf)) if (k.startsWith("sp")) { graf[k].destroy(); delete graf[k]; }
  if (!S.filas.length) { tb.innerHTML = `<tr><td colspan="8" class="vacio">Sin motores en este periodo.</td></tr>`; return; }
  tb.innerHTML = S.filas.map(({ def, tr, pr, sem }, i) => {
    const m = def.motor, ult = tr.puntos[tr.n - 1], e = estadoTxt(tr, def), v = variab(m.codigo), c = ultimoCambio(m.codigo);
    let am, ro;
    if (tr.recien) { am = `<td colspan="2" data-l="Umbrales"><span>Recién intervenido: ${tr.n} de 7 días</span><span class="pv-sub">${esc(tr.cambio.tipo)} · ${T().fCorta(tr.cambio.fecha.slice(0, 10))}</span></td>`; ro = ""; }
    else if (!pr) { am = `<td colspan="2" data-l="Umbrales"><span class="nota">Pocos días con el motor en marcha (${tr.n} de 7)</span></td>`; ro = ""; }
    else if (!esNum(m.amarillo)) { am = `<td colspan="2" data-l="Umbrales"><span class="nota">sin umbrales (aprendiendo)</span></td>`; ro = ""; }
    else {
      am = `<td data-l="A amarillo">${celda(llega(pr.amarillo, m.amarillo, "amarillo"))}</td>`;
      const bajo = pr.bajo && !pr.bajo.nunca && esNum(m.bajo) ? llega(pr.bajo, m.bajo, "el umbral bajo") : null;
      ro = `<td data-l="A rojo">${celda(llega(pr.rojo, m.rojo, "rojo"))}${bajo ? `<span class="pv-sub">bajo: ${bajo.t}</span>` : ""}</td>`;
    }
    return `<tr data-k="${esc(def.k)}" tabindex="0" class="${S.sel === def.k ? "sel" : ""}">
      <td data-l="Motor"><span class="ts-sem ${sem}" aria-label="${{ r: "rojo", a: "amarillo", v: "verde", g: "gris" }[sem]}"></span><b>${esc(def.t)}</b>${esNum(m.amarillo) ? `<span class="pv-sub">amarillo ${num(m.amarillo, 2)} · rojo ${num(m.rojo, 2)} A</span>` : ""}</td>
      <td class="num" data-l="Hoy">${ult ? T().texto(def, ult.v) + " A" : "–"}</td>
      <td class="ts-sp-td"><div class="ts-sp"><canvas id="ts-sp-${i}" aria-hidden="true"></canvas></div></td>
      <td data-l="Cómo va">${e.html}${e.sub ? `<span class="pv-sub">${e.sub}</span>` : ""}</td>
      ${am}${ro}
      <td data-l="Variabilidad" class="ts-var" data-c="${esc(m.codigo)}">${v.html}</td>
      <td data-l="Próximo" class="ts-prox" data-c="${esc(m.codigo)}">${celdaProximo(m.codigo)}</td></tr>`;
  }).join("");
  S.filas.forEach(({ def, sem }, i) => {
    const cv = $("ts-sp-" + i); if (!cv) return;
    const serie = def.serie(T().datos), ys = serie.map((p) => p.v);
    if (!ys.length) return;
    const mn = Math.min(...ys), mx = Math.max(...ys), mid = (mn + mx) / 2;
    const col = css(sem === "r" ? "--mal" : sem === "a" ? "--te-amar" : sem === "g" ? "--texto-3" : "--serie-1");
    graf["sp" + i] = new Chart(cv, { type: "line", data: { labels: serie.map((p) => p.dia), datasets: [{ data: ys, borderColor: col, borderWidth: 1.4, pointRadius: 0, tension: 0.15 }] },
      options: { responsive: true, maintainAspectRatio: false, animation: false, events: [], plugins: { legend: { display: false }, tooltip: { enabled: false } },
        scales: { x: { display: false }, y: { display: false, min: Math.min(mn, mid - MIN_ESCALA), max: Math.max(mx, mid + MIN_ESCALA) } } } });
  });
  document.querySelectorAll("#ts-tb tr[data-k]").forEach((r) => {
    r.onclick = () => escoger(r.dataset.k, true);
    r.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); escoger(r.dataset.k, true); } };
  });
}
/** Cuando terminan los picos (picos.js), solo se rellena la columna de variabilidad y la ficha. */
function picosListos() {
  if (!S.simple || !T()?.datos) return;
  document.querySelectorAll("#ts-tb td.ts-var").forEach((td) => { td.innerHTML = variab(td.dataset.c).html; });
  if (S.sel) { pintarKpis(); if (S.f === "camb") pintarCambios(); if (S.f === "plan") pintarPlan(); pintarNotaPicos(); }
}

function escoger(k, desplazar) {
  if (S.sel !== k) { S.desde = false; S.cambio = null; }
  S.sel = k;
  document.querySelectorAll("#ts-tb tr[data-k]").forEach((r) => r.classList.toggle("sel", r.dataset.k === k));
  document.querySelectorAll("#ts-linea .ts-ind").forEach((b, i) => b.classList.toggle("sel", T().MANT[i]?.k === k));
  pintarFicha(desplazar);
}

// ---------- ficha
function pintarFicha(desplazar) {
  const TV = T(), V = TV.V, def = S.sel ? V.defs[S.sel] : null, ficha = $("ts-ficha");
  ficha.hidden = !def; if (!def) return;
  const tr = V.trs[def.k], esMotor = !!def.motor;
  TV.seleccionar(def.k, false);                         // dibuja la gráfica oficial y pone el motor en picos.js
  const e = estadoTxt(tr, def);
  $("ts-f-tit").textContent = def.t;
  $("ts-f-est").className = `z ${e.j.z}`; $("ts-f-est").textContent = `${e.j.ic} ${e.j.tx}`;
  const pe = TV.periodo;
  $("ts-f-sub").textContent = esMotor
    ? [esNum(def.motor.amarillo) ? `amarillo ${num(def.motor.amarillo, 2)} A · rojo ${num(def.motor.rojo, 2)} A` : "sin umbrales todavía",
       pe.desde ? `${TV.diaCorto(pe.desde)} a ${TV.diaCorto(pe.hasta)}` : "", `${tr.n} días con datos`].filter(Boolean).join(" · ")
    : def.nota;
  $("ts-tabs").hidden = !esMotor; $("ts-kpis").hidden = !esMotor;
  if (!esMotor || (S.f === "plan" && !conPlan())) S.f = "corr";
  for (const b of document.querySelectorAll("#ts-tabs button")) {
    const on = b.dataset.f === S.f; b.classList.toggle("on", on); b.setAttribute("aria-selected", String(on));
    if (b.dataset.f === "camb") { const cs = esMotor ? TV.cambiosDe(def.motor.codigo).filter((c) => !c.anulado) : [];
      b.textContent = `Cambios (${conPlan() ? intervenciones(cs).length : cs.length})`; }
    if (b.dataset.f === "plan") b.hidden = !conPlan();
  }
  for (const f of ["corr", "picos", "camb", "plan"]) $("ts-p-" + f).hidden = S.f !== f;
  $("ts-ctl").hidden = !esMotor;
  if (esMotor) pintarKpis();
  pintarCorriente();
  if (S.f === "picos") pintarNotaPicos();
  if (S.f === "camb") pintarCambios();
  if (S.f === "plan") pintarPlan();
  escribirHash();
  if (desplazar) ficha.scrollIntoView({ behavior: "smooth", block: "start" });
}
function pintarKpis() {
  const TV = T(), def = TV.V.defs[S.sel]; if (!def?.motor) return;
  const tr = TV.V.trs[def.k], pr = TV.V.prs[def.k], ult = tr.puntos[tr.n - 1], c = ultimoCambio(def.motor.codigo), v = variab(def.motor.codigo);
  const ro = tr.recien ? { t: "recién intervenido" } : !pr ? { t: "pocos días" } : llega(pr.rojo, def.motor.rojo, "rojo");
  const k = (l, html) => `<div><span class="l">${l}</span><span class="v">${html}</span></div>`;
  $("ts-kpis").innerHTML =
    k("Hoy", ult ? `${TV.texto(def, ult.v)} A` : "–") +
    k("Ritmo", tr.ajuste && (tr.estado === "alza" || tr.estado === "baja") ? `${signo(porSemana(tr), 2)} A/sem` : `<span class="nota">${tr.estado === "plana" ? "sin tendencia clara" : "–"}</span>`) +
    k("Llega a rojo", `<span class="${ro.c || ""}">${ro.t}</span>`) +
    k("Variabilidad", v.a ? `${v.val || ""} ${v.chip}` : v.html) +
    k("Último cambio", !c ? `<span class="nota">ninguno</span>` : conPlan() && c.intervencion
      ? `${dc(TV.diaProd(c.fecha))} ${esc(c.orden || "intervención")} · ${TV.cambiosDe(def.motor.codigo).filter((x) => !x.anulado && x.intervencion === c.intervencion).length} trabajos`
      : `${dc(TV.diaProd(c.fecha))} ${esc(c.tipo)}`);
}
function pintarNotaPicos() {
  const E = P()?.estado?.();
  $("ts-picos-nota").textContent = !E ? "" : E.error ? "No se pudieron calcular los picos: " + E.error
    : !E.datos ? "Calculando picos y variabilidad… (la primera vez lee las lecturas de cada segundo y puede tardar unos minutos)" : "";
}

// ---------- pestaña Corriente y predicción: «Todo el periodo» o «Desde un cambio»
function cambiosElegibles(def) {
  const TV = T(), serie = def.serie(TV.datos); if (!serie.length) return [];
  const ini = serie[0].dia, fin = serie[serie.length - 1].dia;
  return TV.cambiosDe(def.motor.codigo).filter((c) => !c.anulado).map((c) => ({ c, d: TV.diaProd(c.fecha) }))
    .filter((x) => x.d >= ini && x.d < fin).sort((a, b) => (a.d < b.d ? -1 : 1));
}
function pintarCorriente() {
  const TV = T(), def = TV.V.defs[S.sel]; $("ts-comp").hidden = true;
  if (!def?.motor) return;
  const lista = cambiosElegibles(def), sel = $("ts-cambio");
  sel.replaceChildren(...lista.map((x) => new Option(`${dc(x.d)} · ${x.c.tipo}${x.c.motores.includes("*") ? " (toda la línea)" : ""} · ${x.c.reinicia ? "reinicia" : "solo anotado"}`, x.c.id)));
  if (!lista.length) { S.desde = false; S.cambio = null; }
  else if (!S.cambio || !lista.some((x) => x.c.id === S.cambio)) S.cambio = lista[lista.length - 1].c.id;
  sel.value = S.cambio || ""; sel.hidden = !S.desde || !lista.length; sel.disabled = !lista.length;
  for (const b of document.querySelectorAll("#ts-ctl [data-desde]")) {
    const on = (b.dataset.desde === "1") === S.desde; b.classList.toggle("on", on); b.setAttribute("aria-pressed", String(on));
    if (b.dataset.desde === "1") { b.disabled = !lista.length; b.title = lista.length ? "" : "Este motor no tiene cambios de la bitácora dentro del periodo"; }
  }
  $("ts-ctl-nota").textContent = !lista.length ? "Este motor no tiene cambios de la bitácora dentro del periodo (amplía el periodo para verlos)."
    : S.desde ? "Hasta el siguiente cambio o el último día." : "Así calcula la tabla y el reporte.";
  if (!S.desde) return;
  const c = lista.find((x) => x.c.id === S.cambio)?.c; if (!c) return;
  const R = TV.dibujarDesde(def.k, c); if (!R) return;
  pintarComparacion(def, c, R);
}
function pintarComparacion(def, c, R) {
  const TV = T(), { trD, trA, prD, prA } = R, m = def.motor, of = TV.V.trs[def.k], prO = TV.V.prs[def.k];
  const real = (tr) => tr.estado === "alza" || tr.estado === "baja";
  const ritmo = (tr) => (tr.ajuste ? `${signo(porSemana(tr), 2)} A por semana<span class="pv-sub">${TV.porDia(def, tr)}</span>` : "–");
  const seguro = (tr) => (!tr.ajuste ? "–" : tr.n < 7 ? `Pocos días<span class="pv-sub">${tr.n} de 7</span>`
    : `${real(tr) ? "Seguro" : "No claro"}<span class="pv-sub">señal ÷ ruido ${TV.sxr(tr)}</span>`);
  const rojoA = () => {
    if (!prA || !esNum(m.rojo)) return "–";
    const u = prA.rojo; if (!u) return "–";
    if (u.ya) return `<span class="ts-rojo">ya estaba en rojo</span>`;
    if (u.nunca) return "No se acercaba";
    if (u.masDeUnAnio) return "más de 1 año";
    return u.fecha <= (R.ultimo || u.fecha) ? `<span class="ts-rojo">ya estaría en rojo</span><span class="pv-sub">≈ ${TV.fCorta(u.fecha)} con la rapidez de antes</span>`
      : `≈ ${TV.fCorta(u.fecha)}<span class="pv-sub">con la rapidez de antes</span>`;
  };
  const rojoD = () => {
    if (R.sig) return `<span class="nota">no se proyecta: hubo otro cambio el ${TV.fCorta(R.sig)}</span>`;
    if (trD.recien) return `<span class="nota">Preliminar: ${trD.n} de 7 días</span>`;
    if (!prD || !esNum(m.rojo)) return "–";
    const x = llega(prD.rojo, m.rojo, "rojo"); return `<b>${celda(x)}</b>`;
  };
  const rojoO = of.recien ? { t: `recién intervenido (${of.n} de 7 días)` } : prO?.rojo ? llega(prO.rojo, m.rojo, "rojo") : { t: "–" };
  const ini = (tr) => (tr.puntos?.length ? `${tr.n} días · ${dc(tr.puntos[0].dia)}–${dc(tr.puntos[tr.n - 1].dia)}` : "0 días");
  $("ts-c-na").textContent = ini(trA); $("ts-c-nd").textContent = ini(trD);
  $("ts-c-tb").innerHTML = [
    ["Promedio", trA.n ? `${num(trA.promedio, 2)} A` : "–", trD.n ? `${num(trD.promedio, 2)} A` : "–"],
    ["Ritmo (qué tan rápido sube o baja)", ritmo(trA), `<b>${ritmo(trD)}</b>`],
    ["¿La subida es real?", seguro(trA), seguro(trD)],
    ["Llegaría a rojo" + (esNum(m.rojo) ? ` (${num(m.rojo, 2)} A)` : ""), rojoA(), rojoD()],
  ].map((r) => `<tr><td>${r[0]}</td><td class="num">${r[1]}</td><td class="num">${r[2]}</td></tr>`).join("") +
    `<tr><td>Predicción oficial</td><td class="num" colspan="2">${of.ajuste && real(of) ? `${signo(porSemana(of), 2)} A por semana · ` : ""}rojo: ${rojoO.t}${rojoO.s ? " " + rojoO.s : ""}<span class="pv-sub">${
      of.cambio?.id === c.id ? "este cambio reinicia la tendencia: la oficial ya cuenta desde aquí" : c.reinicia ? "la oficial cuenta desde otro cambio que reinicia" : "mezcla antes y después: el cambio quedó «solo anotado»"}</span></td></tr>`;
  // lectura en palabras
  let L = `Desde «${esc(c.tipo)}» (${dc(R.dc)}) `;
  if (trD.n < 7) L += `solo hay ${trD.n} día${trD.n === 1 ? "" : "s"} con datos: es <b>preliminar</b> (se puede concluir con 7).`;
  else if (!real(trD)) L += `la corriente <b>no tiene una tendencia clara</b> (${num(trD.promedio, 2)} A en promedio).` + (real(trA) && trA.m > 0 ? ` Antes subía ${signo(porSemana(trA), 2)} A por semana.` : "");
  else if (trD.m > 0 && trA.ajuste && real(trA) && trA.m > 0) {
    const r = trA.m / trD.m;
    L += r >= 1.2 ? `la corriente sube <b>${num(r, 1)} veces más lento</b> (${signo(porSemana(trD), 2)} contra ${signo(porSemana(trA), 2)} A por semana).`
      : r <= 0.83 ? `la corriente sube <b>${num(1 / r, 1)} veces más rápido</b> (${signo(porSemana(trD), 2)} contra ${signo(porSemana(trA), 2)} A por semana).`
      : `la corriente sube <b>casi al mismo ritmo</b> que antes (${signo(porSemana(trD), 2)} A por semana).`;
  } else L += `la corriente ${trD.m > 0 ? "sube" : "baja"} <b>${num(Math.abs(porSemana(trD)), 2)} A por semana</b>.`;
  if (prD?.rojo && !prD.rojo.nunca && !prD.rojo.ya && esNum(m.rojo)) L += prD.rojo.masDeUnAnio ? " Con este ritmo tardaría más de 1 año en llegar a rojo." : ` Con este ritmo llegaría a rojo ≈ ${TV.fCorta(prD.rojo.fecha)} (~${Math.round(prD.rojo.dias)} días).`;
  if (prO?.rojo && !c.reinicia && of.cambio?.id !== c.id && prO.rojo.dias != null) L += ` La predicción oficial dice ≈ ${TV.fCorta(prO.rojo.fecha)} porque también cuenta los días de antes.`;
  $("ts-c-lect").innerHTML = L;
  $("tm-det-res").textContent = `Desde el cambio del ${TV.fCorta(R.dc)} (${c.tipo})${R.sig ? ` hasta el ${TV.fCorta(R.sig)}` : ""}: ${trD.n} días` +
    (trD.ajuste ? ` · tendencia ${TV.porDia(def, trD)} · señal ÷ ruido ${TV.sxr(trD)} · ruido ±${TV.texto(def, trD.sigma)}` : "");
  $("ts-comp").hidden = false;
}

// ---------- pestaña Cambios
function pintarCambios() {
  const TV = T(), def = TV.V.defs[S.sel]; if (!def?.motor) return;
  if (conPlan()) { pintarCambiosPlan(def); enlazarCambios(); return; }
  const lista = TV.cambiosDe(def.motor.codigo).filter((c) => !c.anulado).sort((a, b) => (a.fecha < b.fecha ? 1 : -1));
  const serie = def.serie(TV.datos);
  $("ts-camb-tb").innerHTML = !lista.length ? `<tr><td colspan="7" class="vacio">Este motor no tiene cambios registrados en la bitácora.</td></tr>` : lista.map((c) => {
    const E = P()?.efectoDe?.(def.motor.codigo, c), co = E?.medidas?.[0];
    const s = TV.antesDespues(serie, c);
    const ef = !P()?.estado?.().datos ? `<span class="nota">calculando…</span>` : !co ? `<span class="nota">fuera del periodo</span>`
      : `<span class="ef-v ef-${co.ver.c}">${co.ver.t}</span>${co.ritmo?.c === "sig" ? `<span class="pv-sub"><b>${esc(co.ritmo.t)}</b></span>` : ""}`;
    const elegible = cambiosElegibles(def).some((x) => x.c.id === c.id);
    return `<tr data-id="${esc(c.id)}"><td>${TV.fechaHora(c.fecha)}</td><td><b>${esc(c.tipo)}</b>${c.motores.includes("*") ? `<span class="pv-sub">toda la línea</span>` : ""}</td>
      <td>${esc(c.descripcion)}</td><td>${esc(c.quien)}</td><td>${c.reinicia ? `<span class="z z-arr">↺ Reinicia</span>` : `<span class="nota">Solo anotado</span>`}</td>
      <td>${s ? `${num(s.antes, 2)} → <b>${num(s.despues, 2)} A</b><span class="pv-sub">`: "<span>"}${ef}</span></td>
      <td>${elegible ? `<button type="button" class="btn-sec ts-ver-desde" data-id="${esc(c.id)}">Ver tendencia desde aquí</button>` : ""}</td></tr>`;
  }).join("");
  enlazarCambios();
}
function enlazarCambios() {
  document.querySelectorAll("#ts-camb-tb tr[data-id]").forEach((r) => (r.onclick = (e) => {
    if (e.target.closest(".ts-ver-desde")) return;
    P()?.cambio?.(r.dataset.id);
    document.querySelectorAll("#ts-camb-tb tr[data-id]").forEach((x) => x.classList.toggle("sel", x === r));
  }));
  document.querySelectorAll(".ts-ver-desde").forEach((b) => (b.onclick = () => { S.f = "corr"; S.desde = true; S.cambio = b.dataset.id; pintarFicha(true); }));
}

// ---------- mantenimiento por horas de marcha (horas en marcha desde el último cambio de cada tipo, contra su intervalo)
const HM = { horas: null, desde: null, iv: null, porMotor: {}, t: 0, cargando: false, error: null };
const isoL = (f) => `${f.getFullYear()}-${String(f.getMonth() + 1).padStart(2, "0")}-${String(f.getDate()).padStart(2, "0")}`;
const hoyProd = () => { const f = new Date(); f.setHours(f.getHours() - 7); return isoL(f); };
const masDias = (iso, n) => { const [y, m, d] = iso.split("-").map(Number); return isoL(new Date(y, m - 1, d + n)); };
async function cargarHoras() {
  const TV = T(); if (!TV?.bit || HM.cargando) return;
  let desde = masDias(hoyProd(), -28);
  for (const c of TV.bit.cambios || []) if (!c.anulado) { const d = TV.diaProd(c.fecha); if (d < desde) desde = d; }
  if (HM.horas && HM.desde <= desde && Date.now() - HM.t < 600_000) { pintarHoras(); return; }
  HM.cargando = true;
  try {
    const [H, I] = await Promise.all([pedir(`/api/motores/horas?desde=${desde}`), pedir("/api/mantenimiento/intervalos")]);
    HM.horas = H; HM.desde = H.desde || desde; HM.iv = I; HM.t = Date.now(); HM.error = null;
    HM.porMotor = {};
    for (const r of H.dias || []) (HM.porMotor[r.codigo] ??= []).push(r);
  } catch (e) { HM.error = e.message; }
  finally { HM.cargando = false; }
  pintarHoras();
  if (S.f === "plan") pintarPlan();
}
const horasEntre = (codigo, a, b) => (HM.porMotor[codigo] || []).reduce((s, r) => s + (r.dia > a && (!b || r.dia <= b) ? r.horas : 0), 0);
const horasDia = (codigo) => horasEntre(codigo, masDias(hoyProd(), -29), null) / 28;
const intervalos = () => HM.iv?.intervalos || {};
const tiposConIntervalo = () => (HM.iv?.grupos || []).flatMap((g) => g.tipos).filter((t) => intervalos()[t] > 0);
/** Estado de un motor para un tipo: horas desde su último cambio de ese tipo (desde el día siguiente), contra el intervalo. */
function estadoHM(codigo, tipo) {
  const TV = T(), iv = intervalos()[tipo];
  const c = TV.cambiosDe(codigo).filter((x) => !x.anulado && x.tipo === tipo).sort((a, b) => (a.fecha < b.fecha ? 1 : -1))[0];
  if (!c) return { sin: true, iv };
  const d0 = TV.diaProd(c.fecha), h = horasEntre(codigo, d0, null), p = iv ? h / iv : null, hd = horasDia(codigo);
  const faltan = iv ? iv - h : null;
  return { c, d0, h, iv, p, faltan, fecha: faltan > 0 && hd > 0 ? masDias(hoyProd(), Math.ceil(faltan / hd)) : null, clase: p == null ? "" : p >= 1 ? "r" : p >= 0.9 ? "a" : "v" };
}
const barra = (e) => `<div class="ts-bar" role="img" aria-label="${num(100 * e.p, 0)} % del intervalo"><i class="${e.clase}" style="width:${Math.min(100, 100 * e.p)}%"></i><b style="left:${Math.min(99.5, 100 / Math.max(1, e.p))}%"></b></div>`;
const faltaTxt = (e) => (e.faltan <= 0 ? `vencido hace ${num(-e.faltan, 0)} h` : `faltan ${num(e.faltan, 0)} h` + (e.fecha ? ` · ≈ ${T().fCorta(e.fecha)}` : ""));
function celdaProximo(codigo) {
  if (!HM.iv) return `<span class="nota">${HM.error ? "sin datos" : "calculando…"}</span>`;
  const tipos = tiposConIntervalo();
  if (!tipos.length) return `<span class="nota">sin intervalos</span>`;
  const es = tipos.map((t) => ({ t, e: estadoHM(codigo, t) })).filter((x) => !x.e.sin).sort((a, b) => b.e.p - a.e.p);
  if (!es.length) return `<span class="nota">sin registro</span>`;
  const { t, e } = es[0];
  return `<span class="${e.clase === "r" ? "ts-rojo" : e.clase === "a" ? "ts-amb" : ""}">${esc(t)}: ${num(e.h, 0)} de ${num(e.iv, 0)} h</span>${barra(e)}<span class="pv-sub">${faltaTxt(e)}</span>`;
}
/** Intervalo observado de un tipo: horas en marcha entre cambios seguidos del mismo tipo, en todos los motores. */
function observado(tipo) {
  const TV = T(), xs = [];
  for (const { def } of S.filas) {
    const cs = TV.cambiosDe(def.motor.codigo).filter((x) => !x.anulado && x.tipo === tipo).map((x) => TV.diaProd(x.fecha)).sort();
    for (let i = 1; i < cs.length; i++) if (cs[i - 1] >= HM.desde) xs.push(horasEntre(def.motor.codigo, cs[i - 1], cs[i]));
  }
  return xs.length ? { n: xs.length, prom: xs.reduce((a, b) => a + b, 0) / xs.length, min: Math.min(...xs), max: Math.max(...xs), xs } : null;
}
function pintarHoras() {
  if (!S.simple) return;
  document.querySelectorAll("#ts-tb td.ts-prox").forEach((td) => { td.innerHTML = celdaProximo(td.dataset.c); });
  const nota = $("ts-hm-nota"), th = $("ts-hm-th"), tb = $("ts-hm-tb");
  if (!HM.iv) { nota.textContent = HM.error ? "No se pudieron leer las horas de marcha: " + HM.error : "Calculando horas de marcha…"; th.innerHTML = ""; tb.innerHTML = ""; return; }
  const tipos = tiposConIntervalo();
  if (!tipos.length) {
    nota.innerHTML = "Todavía no hay intervalos: con <b>Intervalos…</b> escribe cada cuántas horas en marcha toca cada tipo de cambio (ahí también sale el intervalo observado en la bitácora).";
    th.innerHTML = `<tr><th>Motor</th><th class="num">Horas por día<span class="pv-sub">últimas 4 semanas</span></th></tr>`;
    tb.innerHTML = S.filas.map(({ def }) => `<tr><td><b>${esc(def.t)}</b></td><td class="num">${num(horasDia(def.motor.codigo), 1)} h</td></tr>`).join("");
    return;
  }
  nota.textContent = "";
  th.innerHTML = `<tr><th>Motor</th>${tipos.map((t) => `<th>${esc(t)}<span class="pv-sub">cada ${num(intervalos()[t], 0)} h</span></th>`).join("")}<th class="num">Horas por día<span class="pv-sub">últimas 4 semanas</span></th></tr>`;
  tb.innerHTML = S.filas.map(({ def }) => {
    const c = def.motor.codigo;
    return `<tr><td><b>${esc(def.t)}</b></td>${tipos.map((t) => {
      const e = estadoHM(c, t);
      if (e.sin) return `<td><span class="nota">sin registro</span></td>`;
      return `<td class="ts-hm-c"><span class="${e.clase === "r" ? "ts-rojo" : e.clase === "a" ? "ts-amb" : ""}">${num(e.h, 0)} h · ${num(100 * e.p, 0)} %</span>${barra(e)}<span class="pv-sub">${faltaTxt(e)} · desde el ${dc(e.d0)}</span></td>`;
    }).join("")}<td class="num">${num(horasDia(c), 1)} h</td></tr>`;
  }).join("");
}
function abrirIntervalos() {
  const I = HM.iv; if (!I) return;
  const edita = !!I.puedeEditar, pide = typeof config !== "undefined" && !!config.requiereClave;
  $("ts-iv-tb").innerHTML = (I.grupos || []).map((g) => `<tr><td colspan="3" class="ts-iv-g">${esc(g.grupo)}</td></tr>` + g.tipos.map((t) => {
    const o = observado(t);
    return `<tr><td>${esc(t)}</td><td class="num"><input type="number" min="1" max="100000" step="1" inputmode="numeric" data-t="${esc(t)}" value="${intervalos()[t] ?? ""}" ${edita ? "" : "disabled"} aria-label="Intervalo de ${esc(t)} en horas"></td>
      <td class="num">${o ? `${num(o.prom, 0)} h<span class="pv-sub">${o.n === 1 ? "1 vez" : `${o.n} veces · ${num(o.min, 0)} a ${num(o.max, 0)} h`}</span>` : `<span class="nota">—</span>`}</td></tr>`;
  }).join("")).join("");
  $("ts-iv-solo").hidden = edita; $("ts-iv-guardar").hidden = !edita;
  $("ts-iv-clave-l").hidden = !(edita && pide); $("ts-iv-clave").value = ""; $("ts-iv-error").hidden = true;
  $("ts-iv-dlg").showModal();
}
async function guardarIntervalos(ev) {
  ev.preventDefault();
  const e = $("ts-iv-error"), iv = {};
  for (const x of document.querySelectorAll("#ts-iv-tb input[data-t]")) {
    const v = x.value.trim();
    if (v === "") { iv[x.dataset.t] = null; continue; }
    const n = Number(v);
    if (!(n >= 1 && n <= 100000)) { e.hidden = false; e.textContent = `«${x.dataset.t}»: el intervalo debe ser de 1 a 100 000 horas (o vacío).`; return; }
    iv[x.dataset.t] = n;
  }
  $("ts-iv-guardar").disabled = true;
  try {
    let r; try { r = await fetch("/api/mantenimiento/intervalos", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ intervalos: iv, clave: $("ts-iv-clave").value }) }); }
    catch { throw new Error("No hay conexión con la página."); }
    let d = null; try { d = await r.json(); } catch { /* sin cuerpo */ }
    if (!r.ok) throw new Error(d?.error || `Error ${r.status}`);
    HM.iv = { ...HM.iv, intervalos: d.intervalos };
    $("ts-iv-dlg").close(); pintarHoras(); if (S.f === "plan") pintarPlan();
  } catch (x) { e.hidden = false; e.textContent = x.message; }
  finally { $("ts-iv-guardar").disabled = false; }
}

// ---------- INTERVENCIONES Y PLANEACIÓN (solo con el permiso «planmant»: la compu de la página siempre lo tiene;
// a otro perfil se le da en Ajustes > Accesos, columna «Planeación»). Sin el permiso todo se ve como antes.
const conPlan = () => typeof puede === "function" && puede("planmant");
const MOTIVOS = { preventivo: ["Preventivo", "mo-prev"], condicion: ["Por condición", "mo-cond"], correctivo: ["Correctivo", "mo-corr"], mejora: ["Mejora", "mo-mej"] };
const motivoTag = (m) => { const x = MOTIVOS[m]; return x ? `<span class="ts-mo ${x[1]}">${x[0]}</span>` : `<span class="nota">sin clasificar</span>`; };
const media = (xs) => xs.reduce((a, b) => a + b, 0) / xs.length;
const pval = (p) => (p < 0.001 ? "< 0.001" : num(p, 3));
const diasHasta = (iso) => Math.round((new Date(iso + "T00:00:00") - new Date(hoyProd() + "T00:00:00")) / 864e5);

/** Agrupa cambios en intervenciones: los trabajos del mismo paro comparten «intervencion»; un registro suelto es una intervención de un trabajo. */
function intervenciones(cambios) {
  const G = new Map();
  for (const c of cambios) { const k = c.intervencion || c.id; if (!G.has(k)) G.set(k, []); G.get(k).push(c); }
  return [...G.values()].map((cs) => ({ cs, c: cs[0], tipos: cs.map((x) => x.tipo), fecha: cs[0].fecha, motivo: cs.find((x) => x.motivo)?.motivo || null }))
    .sort((a, b) => (a.fecha < b.fecha ? 1 : -1));
}
const pctDe = (m) => (m?.w?.ma ? (100 * m.w.d) / Math.abs(m.w.ma) : 0);
const bajo = (m) => !!m?.w && m.w.p < 0.05 && m.w.d < 0, subio = (m) => !!m?.w && m.w.p < 0.05 && m.w.d > 0;
function celdaMedida(m) {
  if (!m || !m.w) return `<span class="nota">${esc(m?.ver?.t || "–")}</span>`;
  const sig = m.w.p < 0.05;
  return `${num(m.w.ma * m.f, m.dec)} → <b>${num(m.w.mb * m.f, m.dec)} ${m.u}</b><span class="pv-sub">${signo(pctDe(m), m.campo === "desviacion" ? 0 : 1)} %${sig ? ` · p = ${pval(m.w.p)}` : " · sin salto claro"}</span>`;
}
/** Resultado de la intervención: qué medidas tuvieron efecto (misma regla del efecto de cada cambio). */
function resultado(m) {
  const si = m.filter((x) => x?.ver?.c === "sig");
  if (si.length) return `<span class="ef-v ef-sig">Tuvo efecto</span><span class="pv-sub">${si.map((x) => x.nombre.toLowerCase()).join(" y ")}</span>`;
  const co = m[0]?.ver || { c: "faltan", t: "Faltan días" };
  return `<span class="ef-v ef-${co.c}">${esc(co.t)}</span>`;
}
/**
 * «Firma» del cambio: QUÉ se movió dice qué tipo de trabajo ayudó. Bajó la variabilidad sin mover el nivel = fricción que va
 * y viene (baleros, curvas, ruedas). Bajó el nivel parejo = carga o arrastre constante (lubricación, tensión, alineación).
 * Con un solo evento no se puede separar el efecto de cada trabajo: es una pista, no una prueba.
 */
function firma(E) {
  const [co, va, pi] = E.medidas, r = co?.ritmo;
  if ([co, va, pi].every((m) => !m?.w)) return { k: "faltan", t: "faltan días antes o después para leer la firma" };
  if (bajo(va) && !(bajo(co) && Math.abs(pctDe(co)) >= 3))
    return { k: "variab", t: `bajó la variabilidad (${signo(pctDe(va), 0)} %)${bajo(pi) ? " y los picos" : ""} pero el nivel casi no: firma de fricción que va y viene (baleros, curvas, ruedas)`, pista: /balero|chumacera|curva|rueda|trolley/i };
  if (bajo(co) && !bajo(va)) return { k: "nivel", t: `bajó el nivel parejo (${signo(pctDe(co), 1)} %) sin cambiar la variabilidad: firma de carga o arrastre constante (lubricación, tensión, alineación)`, pista: /lubrica|tensi|alinea|cadena/i };
  if (bajo(co) && bajo(va)) return { k: "ambos", t: `bajaron el nivel (${signo(pctDe(co), 1)} %) y la variabilidad (${signo(pctDe(va), 0)} %): ayudó en las dos cosas`, pista: null };
  if (r?.c === "sig" && r.mejor) return { k: "ritmo", t: `no hubo salto, pero cambió el ritmo (${r.t.replace("Ritmo: ", "")}): el desgaste avanza más lento`, pista: null };
  if (subio(co) || subio(va)) return { k: "peor", t: `subió ${subio(co) ? "el nivel" : "la variabilidad"} después del cambio: revisa que el trabajo haya quedado bien (ajuste, apriete, lubricante)`, pista: null };
  return { k: "nada", t: "ninguna medida cambió de forma clara", pista: null };
}
function textoFirma(I, F) {
  let t = `<b>Firma del ${dc(T().diaProd(I.fecha))}</b>${I.cs.length > 1 ? ` (${I.cs.length} trabajos)` : ` (${esc(I.tipos[0])})`}: ${F.t}.`;
  if (I.cs.length > 1 && F.pista) {
    const q = I.tipos.filter((x) => F.pista.test(x));
    if (q.length && q.length < I.tipos.length) t += ` Por la firma, lo que más ayudó fue probablemente <b>${q.map(esc).join(" / ")}</b> (con un solo evento no se puede separar).`;
  }
  return t;
}
const CAMB_TH = () => `<tr><th>Fecha</th><th>Intervención</th><th>Por qué</th><th>Corriente</th><th>Variabilidad</th><th>Pico en marcha</th><th>Ritmo</th><th>Resultado</th><th></th></tr>`;
function pintarCambiosPlan(def) {
  const TV = T(), cod = def.motor.codigo, L = intervenciones(TV.cambiosDe(cod).filter((c) => !c.anulado));
  const listo = !!P()?.estado?.().datos, notas = [];
  $("ts-camb-th").innerHTML = CAMB_TH();
  $("ts-camb-tb").innerHTML = !L.length ? `<tr><td colspan="9" class="vacio">Este motor no tiene intervenciones registradas en la bitácora.</td></tr>` : L.map((I) => {
    const E = listo ? P()?.efectoDe?.(cod, I.c) : null, m = E?.medidas || [];
    const cel = (x) => (!listo ? `<span class="nota">calculando…</span>` : !E ? `<span class="nota">fuera del periodo</span>` : celdaMedida(x));
    const ri = m[0]?.ritmo;
    const rit = !E ? "" : ri?.c === "sig" ? `<b>${esc(ri.t.replace("Ritmo: ", ""))}</b><span class="pv-sub">${signo(ri.a * 7, 2)} → ${signo(ri.d * 7, 2)} A/sem</span>`
      : `<span class="nota">${esc((ri?.t || "–").replace("Ritmo: ", ""))}</span>`;
    if (E && notas.length < 3) { const F = firma(E); if (F.k !== "faltan") notas.push(textoFirma(I, F)); }
    const n = I.cs.length, folio = I.c.orden || "";
    const tit = folio ? `${folio}${n > 1 ? ` · ${n} trabajos` : ""}` : n > 1 ? `${n} trabajos` : I.tipos[0];
    const sub = [folio || n > 1 ? I.tipos.join(" · ") : "", I.c.motores.includes("*") ? "toda la línea" : ""].filter(Boolean).join(" · ");
    const elegible = cambiosElegibles(def).some((x) => x.c.id === I.c.id);
    return `<tr data-id="${esc(I.c.id)}"><td>${TV.fechaHora(I.fecha)}</td>
      <td><b>${esc(tit)}</b>${sub ? `<span class="pv-sub">${esc(sub)}</span>` : ""}<span class="pv-sub">${esc(I.c.descripcion)} — ${esc(I.c.quien)} · ${I.c.reinicia ? "↺ reinicia" : "solo anotado"}</span></td>
      <td>${motivoTag(I.motivo)}</td><td>${cel(m[0])}</td><td>${cel(m[1])}</td><td>${cel(m[2])}</td><td>${rit}</td><td>${listo && E ? resultado(m) : ""}</td>
      <td>${elegible ? `<button type="button" class="btn-sec ts-ver-desde" data-id="${esc(I.c.id)}">Ver tendencia desde aquí</button>` : ""}</td></tr>`;
  }).join("");
  $("ts-firma").innerHTML = notas.join("<br>") + (notas.length ? `<span class="pv-sub">La firma es una pista: qué medida se movió dice qué tipo de trabajo ayudó. Para confirmarlo, compara con otras veces que se hizo el trabajo solo.</span>` : "");
  $("ts-firma").hidden = !notas.length;
}

// ---- Planear la próxima
const PL = { d: null, cargando: false, error: null, sel: null, filas: [] };
let gPlan = null;
async function cargarPlan() {
  if (PL.d || PL.cargando || !conPlan()) return;
  PL.cargando = true;
  try { PL.d = await pedir("/api/mantenimiento/plan"); PL.error = null; } catch (e) { PL.error = e.message; }
  finally { PL.cargando = false; }
  if (S.f === "plan") pintarPlan();
}
const senal = (t) => PL.d?.senales?.[t] || "ninguna";
const prep = (t) => PL.d?.preparacion?.[t] ?? 0;
const SENAL_TXT = { amarillo: "corriente a amarillo", variabilidad: "variabilidad regresa", ritmo: "ritmo regresa", ninguna: "solo por horas" };
const rangoTxt = (ult, pronto, tarde) => (pronto == null ? "" : `entre ${T().fCorta(masDias(ult, Math.max(0, Math.round(pronto))))} y ${tarde != null && tarde <= 365 ? T().fCorta(masDias(ult, Math.round(tarde))) : "más de 1 año"}`);
const horasA = (cod, fecha) => { const d = diasHasta(fecha), hd = horasDia(cod); return d > 0 && hd > 0 ? ` · ≈ ${num(d * hd, 0)} h` : ""; };
const esperando = (n) => ({ t: `Esperando datos (${n} de 7)`, nota: true, espera: true });
/** Por condición: cuándo la señal escogida dice que ya toca, con la tendencia desde el último cambio de ese tipo. */
function porCondicion(def, tipo, c) {
  const TV = T(), s = senal(tipo), cod = def.motor.codigo;
  if (s === "ninguna") return { t: "—", nota: true };
  if (s === "amarillo") {
    if (!esNum(def.motor.amarillo)) return { t: "sin umbrales (aprendiendo)", nota: true };
    let tr = null, pr = null, de = "tendencia oficial";
    if (c) {
      const R = TV.analizarDesde(def, c);
      if (!R.sig) { if (R.trD.n < 7) return esperando(R.trD.n); tr = R.trD; pr = R.prD; de = "desde el cambio"; }
    }
    if (!tr) { tr = TV.V.trs[def.k]; pr = TV.V.prs[def.k]; }
    const u = pr?.amarillo;
    if (!u) return tr && (tr.recien || tr.estado === "pocos") ? esperando(tr.n) : { t: "–", nota: true };
    if (u.ya) return { t: "Ya está en amarillo", fecha: hoyProd(), c: "ts-amb", sub: de };
    if (u.nunca) return { t: "No se acerca", nota: true, sub: `${de} · la corriente no sube de verdad` };
    if (u.masDeUnAnio) return { t: "más de 1 año", nota: true, sub: de };
    return { t: `≈ ${TV.fCorta(u.fecha)}`, fecha: u.fecha, sub: `${rangoTxt(pr.ult, u.pronto, u.tarde)}${horasA(cod, u.fecha)} · ${de}`,
             como: `Corriente ${de}: llega al amarillo (${num(def.motor.amarillo, 2)} A) ≈ ${TV.fCorta(u.fecha)}. Es la misma predicción de «Corriente y predicción»; para verla en la gráfica usa «Desde un cambio».` };
  }
  if (!c) return { t: "sin cambio de referencia", nota: true, sub: "se compara contra lo de antes del último cambio de este tipo" };
  if (s === "ritmo") {
    const R = TV.analizarDesde(def, c);
    if (R.trD.n < 7) return esperando(R.trD.n);
    if (!R.trA?.ajuste || R.trA.n < 7) return { t: "faltan días antes del cambio", nota: true, sub: "amplía el periodo" };
    const a = R.trA.m / kDe(R.trA), d = R.trD.m / kDe(R.trD), txt = `${signo(d * 7, 2)} A/sem; antes ${signo(a * 7, 2)}`;
    if (a > 0 && d >= a) return { t: "Ya regresó al ritmo de antes", fecha: hoyProd(), c: "ts-amb", sub: txt };
    return { t: "Sin señal todavía", nota: true, sub: `${txt} · solo avisa, no da fecha${R.sig ? " · hasta el siguiente cambio" : ""}` };
  }
  // variabilidad: días para que la variabilidad desde el cambio regrese al promedio de los 7 días de antes
  const E = P()?.estado?.(); if (!E?.datos) return { t: E?.error ? "sin datos de picos" : "calculando…", nota: true };
  const l = (E.M[cod] || []).filter((r) => esNum(r.desviacion)), d0 = TV.diaProd(c.fecha);
  const antes = l.filter((r) => r.dia < d0).slice(-7), desp = l.filter((r) => r.dia > d0);
  if (antes.length < 3) return { t: "faltan días antes del cambio", nota: true, sub: "amplía el periodo" };
  if (desp.length < 7) return esperando(desp.length);
  const meta = media(antes.map((r) => r.desviacion));
  const tr = window.TendCalc.tendencia(desp.map((r) => ({ dia: r.dia, v: r.desviacion })));
  const k = kDe(tr), ult = tr.puntos[tr.n - 1].dia, G = { antes, desp, tr, meta, k, ult };
  const base = `Nivel de antes = promedio de la variabilidad de los ${antes.length} días antes del cambio: ${num(meta * 1000, 1)} mA. Desde el cambio (${tr.n} días)`;
  if (tr.final >= meta) return { t: "Ya regresó al nivel de antes", fecha: hoyProd(), c: "ts-amb", graf: G, como: `${base} ya está en ${num(tr.final * 1000, 1)} mA: la mejora del cambio ya se perdió.` };
  if (tr.estado !== "alza") return { t: "No se acerca", nota: true, sub: "la variabilidad no sube de verdad", graf: G, como: `${base} no sube de verdad (señal÷ruido < 2): por condición todavía no toca; manda el intervalo por horas.` };
  const cal = (m) => (m > 0 ? ((meta - tr.final) / m) * k : null);
  const d = cal(tr.m), pronto = cal(tr.m + 2 * tr.ee), tarde = cal(tr.m - 2 * tr.ee);
  if (d > 365) return { t: "más de 1 año", nota: true, graf: G };
  const fecha = masDias(ult, Math.ceil(d));
  return { t: `≈ ${TV.fCorta(fecha)}`, fecha, sub: `${rangoTxt(ult, pronto, tarde)}${horasA(cod, fecha)}`, graf: { ...G, fecha },
           como: `${base} sube ${signo((tr.m / k) * 7 * 1000, 2)} mA por semana. A ese ritmo regresa a ${num(meta * 1000, 1)} mA ≈ ${TV.fCorta(fecha)} (${rangoTxt(ult, pronto, tarde)}).` };
}
function fechaPorHoras(cod, faltan) {
  if (faltan <= 0) return hoyProd();
  const hd = horasDia(cod); return hd > 0 ? masDias(hoyProd(), Math.ceil(faltan / hd)) : null;
}
function filaPlan(def, tipo) {
  const TV = T(), cod = def.motor.codigo;
  const c = TV.cambiosDe(cod).filter((x) => !x.anulado && x.tipo === tipo).sort((a, b) => (a.fecha < b.fecha ? 1 : -1))[0] || null;
  const cond = porCondicion(def, tipo, c);
  const e = estadoHM(cod, tipo);
  const hor = !e.iv ? { t: "sin intervalo", nota: true } : e.sin ? { t: "sin registro", nota: true, sub: `cada ${num(e.iv, 0)} h` }
    : { t: e.faltan <= 0 ? "Vencido" : `≈ ${TV.fCorta(fechaPorHoras(cod, e.faltan) || hoyProd())}`, fecha: fechaPorHoras(cod, e.faltan), c: e.clase === "r" ? "ts-rojo" : e.clase === "a" ? "ts-amb" : "",
        sub: `${num(e.h, 0)} de ${num(e.iv, 0)} h · ${faltaTxt(e).replace(/ · ≈.*/, "")}` };
  const o = observado(tipo);
  let obs = { t: "—", nota: true, sub: o ? "" : "todavía no hay 2 cambios seguidos" };
  if (o) {
    // Con 3 ciclos o más: el mínimo, sin contar ciclos de menos del 30 % de la mediana (trabajos repetidos o extra, no un ciclo de vida)
    const ord = [...o.xs].sort((a, b) => a - b), med = ord[Math.floor(ord.length / 2)], utiles = ord.filter((x) => x >= 0.3 * med), cortos = ord.length - utiles.length;
    const usa = o.n >= 3 ? utiles[0] : o.prom, h = c ? horasEntre(cod, TV.diaProd(c.fecha), null) : null, f = c ? fechaPorHoras(cod, usa - h) : null;
    obs = { t: c ? (usa - h <= 0 ? "Ya pasó" : `≈ ${TV.fCorta(f)}`) : `cada ~${num(usa, 0)} h`, fecha: o.n >= 3 ? f : null, nota: o.n < 3,
            sub: o.n >= 3 ? `mínimo de ${o.n} veces: ${num(usa, 0)} h${cortos ? ` (sin ${cortos} muy ${cortos === 1 ? "corto" : "cortos"})` : ""}` : `${o.n === 1 ? "1 vez" : `${o.n} veces`}: ~${num(o.prom, 0)} h · solo referencia` };
  }
  const cand = [[cond.fecha, "condición"], [hor.fecha, "horas"], [obs.fecha, "observado"]].filter(([f]) => f).sort((a, b) => (a[0] < b[0] ? -1 : 1));
  const sug = cand[0] || null, p = prep(tipo), ini = sug ? masDias(sug[0], -p) : null, hoy = hoyProd();
  return { tipo, c, cond, hor, obs, sug, p, ini, ya: sug && sug[0] <= hoy, yaPlan: ini && ini <= hoy };
}
function tiposPlan(def) {
  const TV = T(), cod = def.motor.codigo, hechos = new Set(TV.cambiosDe(cod).filter((x) => !x.anulado).map((x) => x.tipo));
  return (PL.d?.grupos || []).flatMap((g) => g.tipos).filter((t) => intervalos()[t] > 0 || senal(t) !== "ninguna" || hechos.has(t));
}
const celdaPl = (x) => `<span class="${x.nota ? "nota" : x.c || ""}">${esc(x.t)}</span>${x.sub ? `<span class="pv-sub">${esc(x.sub)}</span>` : ""}`;
function pintarPlan() {
  const TV = T(), def = TV.V.defs[S.sel], nota = $("ts-pl-nota"), tb = $("ts-pl-tb");
  if (!def?.motor || !conPlan()) return;
  if (!PL.d) { nota.textContent = PL.error ? "No se pudo leer la planeación: " + PL.error : "Cargando…"; tb.innerHTML = ""; $("ts-pl-det").hidden = true; cargarPlan(); return; }
  if (!HM.iv) { nota.textContent = HM.error ? "No se pudieron leer las horas de marcha: " + HM.error : "Calculando horas de marcha…"; tb.innerHTML = ""; return; }
  const tipos = tiposPlan(def);
  PL.filas = tipos.map((t) => filaPlan(def, t)).sort((a, b) => (a.sug?.[0] || "9999") < (b.sug?.[0] || "9999") ? -1 : (a.sug?.[0] || "9999") > (b.sug?.[0] || "9999") ? 1 : a.tipo.localeCompare(b.tipo, "es"));
  nota.innerHTML = !tipos.length ? "Ningún trabajo tiene intervalo ni señal para este motor. Con <b>Señales y preparación…</b> escoge qué señal avisa cada trabajo, o pon intervalos en el panel de horas de marcha." : "";
  tb.innerHTML = PL.filas.map((f) => {
    const sug = !f.sug ? `<span class="nota">—</span>` : f.ya ? `<b class="ts-rojo">Ya</b><span class="pv-sub">por ${f.sug[1]}</span>` : `<b>${TV.fCorta(f.sug[0])}</b><span class="pv-sub">por ${f.sug[1]} · en ${diasHasta(f.sug[0])} días</span>`;
    const ini = !f.ini ? `<span class="nota">—</span>` : f.yaPlan ? `<b class="ts-rojo">¡Ya!</b><span class="pv-sub">${f.p ? `${num(f.p, 0)} días de preparación` : "sin preparación"}</span>`
      : `${TV.fCorta(f.ini)}<span class="pv-sub">${f.p ? `${num(f.p, 0)} días de preparación` : "sin preparación"}</span>`;
    return `<tr data-t="${esc(f.tipo)}" class="${f.tipo === PL.sel ? "sel" : ""}${f.cond.graf ? " ts-pl-clic" : ""}"><td><b>${esc(f.tipo)}</b><span class="pv-sub">${f.c ? `último: ${dc(TV.diaProd(f.c.fecha))}` : "sin registro"}</span></td>
      <td data-l="Señal">${esc(SENAL_TXT[senal(f.tipo)] || senal(f.tipo))}</td><td data-l="Por condición">${celdaPl(f.cond)}</td><td data-l="Por horas">${celdaPl(f.hor)}</td>
      <td data-l="Observado">${celdaPl(f.obs)}</td><td data-l="Sugerido">${sug}</td><td data-l="Empieza a planear">${ini}</td></tr>`;
  }).join("") || `<tr><td colspan="7" class="vacio">Sin trabajos para planear.</td></tr>`;
  if (!PL.filas.some((f) => f.tipo === PL.sel && (f.cond.graf || f.cond.como))) PL.sel = (PL.filas.find((f) => f.cond.graf) || PL.filas.find((f) => f.cond.como))?.tipo || null;
  document.querySelectorAll("#ts-pl-tb tr[data-t]").forEach((r) => (r.onclick = () => { PL.sel = r.dataset.t; pintarPlan(); }));
  pintarPlanDet(def);
}
function pintarPlanDet(def) {
  const f = PL.filas.find((x) => x.tipo === PL.sel), cont = $("ts-pl-det");
  gPlan?.destroy(); gPlan = null;
  cont.hidden = !f || !(f.cond.graf || f.cond.como); if (cont.hidden) return;
  document.querySelectorAll("#ts-pl-tb tr[data-t]").forEach((r) => r.classList.toggle("sel", r.dataset.t === PL.sel));
  $("ts-pl-como").innerHTML = esc(f.cond.como || "");
  const G = f.cond.graf;
  $("ts-pl-gtit").textContent = G ? `${f.tipo}: variabilidad desde el cambio y su proyección` : `${f.tipo}: por condición`;
  $("ts-pl-g").parentElement.hidden = !G; $("ts-pl-ley").hidden = !G;
  if (!G) return;
  const TV = T(), dias = [...G.antes.map((r) => r.dia), ...G.desp.map((r) => r.dia)];
  const fin = G.fecha && diasHasta(G.fecha) <= 180 ? G.fecha : null;
  if (fin) for (let d = masDias(G.ult, 7); d < fin; d = masDias(d, 7)) dias.push(d);
  if (fin && fin > G.ult) dias.push(fin);
  const ix = Object.fromEntries(dias.map((d, i) => [d, i])), vacio = () => dias.map(() => null);
  const pA = vacio(), pD = vacio(), tD = vacio(), pr = vacio();
  G.antes.forEach((r) => (pA[ix[r.dia]] = r.desviacion * 1000));
  G.desp.forEach((r, i) => { pD[ix[r.dia]] = r.desviacion * 1000; if (G.tr.ajuste) tD[ix[r.dia]] = G.tr.ajuste[i] * 1000; });
  if (fin && G.tr.ajuste) for (const d of dias) if (d >= G.ult) pr[ix[d]] = (G.tr.final + (G.tr.m / G.k) * diasHasta(d) - (G.tr.m / G.k) * diasHasta(G.ult)) * 1000;
  const cAntes = css("--te-antes"), cAzul = css("--serie-1"), cT = css("--te-tend"), cP = css("--te-pred"), cA = css("--te-amar");
  const ds = [
    { label: "Antes del cambio", data: pA, borderColor: cAntes, backgroundColor: cAntes, showLine: false, pointRadius: 2.6 },
    { label: "Desde el cambio", data: pD, borderColor: cAzul, backgroundColor: cAzul, showLine: false, pointRadius: 2.6 },
    { label: "Tendencia desde el cambio", data: tD, borderColor: cT, borderDash: [5, 4], borderWidth: 1.4, pointRadius: 0, spanGaps: true },
    { label: "Nivel de antes (señal)", data: dias.map(() => G.meta * 1000), borderColor: cA, borderDash: [6, 3], borderWidth: 1.5, pointRadius: 0 },
  ];
  if (fin) ds.push({ label: "Proyección", data: pr, borderColor: cP, borderDash: [3, 3], borderWidth: 1.6, pointRadius: 0, spanGaps: true });
  gPlan = new Chart($("ts-pl-g"), { type: "line", data: { labels: dias.map(dc), datasets: ds },
    options: { responsive: true, maintainAspectRatio: false, animation: false, interaction: { mode: "index", intersect: false },
      plugins: { legend: { display: false }, tooltip: { callbacks: { label: (x) => (x.raw == null ? null : `${x.dataset.label}: ${num(x.raw, 1)} mA`) } } },
      scales: { x: { grid: { display: false }, ticks: { maxTicksLimit: 8, maxRotation: 0, color: css("--texto-2") } },
                y: { grid: { color: css("--rejilla") }, grace: "8%", ticks: { color: css("--texto-2"), callback: (v) => num(v, 0) + " mA" } } } } });
  const it = (c, t, g) => `<span><i class="${g ? "guion" : "punto"}" style="${g ? "color" : "background"}:${c}"></i>${t}</span>`;
  $("ts-pl-ley").innerHTML = [it(cAntes, "Antes del cambio"), it(cAzul, "Desde el cambio"), it(cT, "Tendencia desde el cambio", 1), it(cA, "Señal: nivel de antes del cambio", 1),
    ...(fin ? [it(cP, "Proyección", 1)] : [])].join("");
}
function abrirPlanDlg() {
  const D = PL.d; if (!D) return;
  const edita = !!D.puedeEditar, pide = typeof config !== "undefined" && !!config.requiereClave, dis = edita ? "" : "disabled";
  $("ts-pl-dtb").innerHTML = (D.grupos || []).map((g) => `<tr><td colspan="3" class="ts-iv-g">${esc(g.grupo)}</td></tr>` + g.tipos.map((t) =>
    `<tr><td>${esc(t)}</td><td><select data-t="${esc(t)}" ${dis} aria-label="Señal de ${esc(t)}">${(D.opciones || []).map((o) => `<option value="${o}" ${senal(t) === o ? "selected" : ""}>${o}</option>`).join("")}</select></td>
      <td class="num"><input type="number" min="0" max="365" step="1" inputmode="numeric" data-p="${esc(t)}" value="${D.preparacion?.[t] ?? ""}" ${dis} aria-label="Días de preparación de ${esc(t)}"></td></tr>`).join("")).join("");
  $("ts-pl-solo").hidden = edita; $("ts-pl-guardar").hidden = !edita;
  $("ts-pl-clave-l").hidden = !(edita && pide); $("ts-pl-clave").value = ""; $("ts-pl-error").hidden = true;
  $("ts-pl-dlg").showModal();
}
async function guardarPlan(ev) {
  ev.preventDefault();
  const e = $("ts-pl-error"), senales = {}, preparacion = {};
  for (const x of document.querySelectorAll("#ts-pl-dtb select[data-t]")) senales[x.dataset.t] = x.value;
  for (const x of document.querySelectorAll("#ts-pl-dtb input[data-p]")) {
    const v = x.value.trim(); if (v === "") { preparacion[x.dataset.p] = null; continue; }
    const n = Number(v);
    if (!(n >= 0 && n <= 365)) { e.hidden = false; e.textContent = `«${x.dataset.p}»: la preparación debe ser de 0 a 365 días (o vacío).`; return; }
    preparacion[x.dataset.p] = n;
  }
  $("ts-pl-guardar").disabled = true;
  try {
    let r; try { r = await fetch("/api/mantenimiento/plan", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ senales, preparacion, clave: $("ts-pl-clave").value }) }); }
    catch { throw new Error("No hay conexión con la página."); }
    let d = null; try { d = await r.json(); } catch { /* sin cuerpo */ }
    if (!r.ok) throw new Error(d?.error || `Error ${r.status}`);
    PL.d = { ...PL.d, senales: d.senales, preparacion: d.preparacion };
    $("ts-pl-dlg").close(); pintarPlan();
  } catch (x) { e.hidden = false; e.textContent = x.message; }
  finally { $("ts-pl-guardar").disabled = false; }
}

// ---- ¿Por qué se interviene? (en el panel de la bitácora): intervenciones por mes según su motivo
let gMot = null;
const MOT_ORDEN = [["correctivo", "--mal", "Correctivo"], ["condicion", "--te-amar", "Por condición"], ["preventivo", "--serie-1", "Preventivo"], ["mejora", "--te-cambio", "Mejora"], [null, "--te-antes", "Sin clasificar"]];
function pintarMotivos() {
  const caja = $("ts-motivos"), B = T()?.bit;
  caja.hidden = !(S.bit && conPlan() && B); gMot?.destroy(); gMot = null;
  if (caja.hidden) return;
  const L = intervenciones((B.cambios || []).filter((c) => !c.anulado)), meses = {};
  for (const I of L) { const m = T().diaProd(I.fecha).slice(0, 7), k = MOTIVOS[I.motivo] ? I.motivo : null; (meses[m] ??= { tot: 0 }); meses[m].tot++; meses[m][k] = (meses[m][k] || 0) + 1; }
  const ks = Object.keys(meses).sort().slice(-12);
  const nomMes = (m) => new Date(+m.slice(0, 4), +m.slice(5, 7) - 1, 1).toLocaleDateString(LOC, { month: "short", year: "numeric" }).replace(".", "");
  const pc = (m, k) => (meses[m].tot ? `${num((100 * (meses[m][k] || 0)) / meses[m].tot, 0)} %` : "–");
  $("ts-mot-tb").innerHTML = !ks.length ? `<tr><td colspan="5" class="vacio">Todavía no hay intervenciones en la bitácora.</td></tr>`
    : ks.slice().reverse().map((m) => `<tr><td>${nomMes(m)}</td><td class="num">${meses[m].tot}</td><td class="num">${pc(m, "correctivo")}</td><td class="num">${pc(m, "condicion")}</td><td class="num">${pc(m, null)}</td></tr>`).join("");
  $("ts-mot-ley").innerHTML = MOT_ORDEN.map(([, v, t]) => `<span><i class="punto" style="background:${css(v)}"></i>${t}</span>`).join("");
  if (!ks.length) return;
  gMot = new Chart($("ts-mot-g"), { type: "bar",
    data: { labels: ks.map(nomMes), datasets: MOT_ORDEN.map(([k, v, t]) => ({ label: t, data: ks.map((m) => meses[m][k] || 0), backgroundColor: css(v), stack: "m" })) },
    options: { responsive: true, maintainAspectRatio: false, animation: false, plugins: { legend: { display: false } },
      scales: { x: { stacked: true, grid: { display: false }, ticks: { color: css("--texto-2") } },
                y: { stacked: true, beginAtZero: true, grid: { color: css("--rejilla") }, ticks: { precision: 0, color: css("--texto-2") } } } } });
}

// ---------- arranque
function iniciar() {
  $("ts-iv-btn").onclick = abrirIntervalos;
  $("ts-iv-cancelar").onclick = () => $("ts-iv-dlg").close();
  $("ts-iv-form").onsubmit = guardarIntervalos;
  $("ts-pl-btn").onclick = abrirPlanDlg;
  $("ts-pl-cancelar").onclick = () => $("ts-pl-dlg").close();
  $("ts-pl-form").onsubmit = guardarPlan;
  for (const b of document.querySelectorAll("#ts-tabs button")) b.onclick = () => { S.f = b.dataset.f; pintarFicha(false); };
  for (const b of document.querySelectorAll("#ts-ctl [data-desde]")) b.onclick = () => { S.desde = b.dataset.desde === "1"; pintarFicha(false); };
  $("ts-cambio").onchange = () => { S.cambio = $("ts-cambio").value; pintarFicha(false); };
  $("ts-bit-btn").onclick = () => { S.bit = !S.bit; pintarBarra(); if (S.bit) $("ts-bit").scrollIntoView({ behavior: "smooth", block: "nearest" }); };
  $("ts-nuevo").onclick = () => T()?.abrirRegistro();
  $("ts-completa").onclick = () => { S.simple = false; pintar(); T()?.seleccionar(S.sel, false); window.scrollTo({ top: 0 }); };
  $("ts-simple").onclick = () => { S.simple = true; pintar(); window.scrollTo({ top: 0 }); };
}
if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", iniciar); else iniciar();

window.Simple = { pintar, picosListos };
})();
