/* Dibuja el "Reporte de motores · Conveyor" con los datos que deja reportes.js (pestaña que lo abrió).
   La tendencia y la proyección ya vienen calculadas (mismos cálculos que Tendencias); aquí solo se agregan las pruebas
   estadísticas (prueba t de la pendiente, intervalo de 95 %, Welch) y se arma el documento.
   Color SOLO en lo esencial: rojo = tendencia significativa hacia un umbral, ámbar = ya fuera de su rango (franja del
   motor, último día, proyección y resultado). Lo demás en negro, y en gris lo que no es significativo. */
(() => {
"use strict";

const $ = (id) => document.getElementById(id);
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const MES = ["ene", "feb", "mar", "abr", "may", "jun", "jul", "ago", "sep", "oct", "nov", "dic"], DS = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];
const aF = (s) => { const [y, m, d] = s.slice(0, 10).split("-").map(Number); return new Date(y, m - 1, d); };
const p2 = (x) => String(x).padStart(2, "0");
const iso = (f) => `${f.getFullYear()}-${p2(f.getMonth() + 1)}-${p2(f.getDate())}`;
const suma = (s, n) => { const f = aF(s); f.setDate(f.getDate() + n); return iso(f); };
const ANIO = new Date().getFullYear();
const fc = (s) => { const f = aF(s); return `${f.getDate()} ${MES[f.getMonth()]}${f.getFullYear() !== ANIO ? " " + f.getFullYear() : ""}`; };
const fcA = (s) => { const f = aF(s); return `${f.getDate()} ${MES[f.getMonth()]} ${f.getFullYear()}`; };
const dc = (s) => { const f = aF(s); return `${DS[f.getDay()]} ${p2(f.getDate())}/${p2(f.getMonth() + 1)}`; };
const num = (v, d = 2) => (v == null || !isFinite(v) ? "–" : v.toLocaleString("es-MX", { minimumFractionDigits: d, maximumFractionDigits: d }));
const pc = (v, d = 1) => (v == null || !isFinite(v) ? "–" : (v > 0 ? "+" : v < 0 ? "−" : "±") + num(Math.abs(v), d) + " %");
const A = (v) => num(v, 2) + " A";
const porDia = (m) => (m > 0 ? "+" : "−") + num(Math.abs(m), Math.abs(m) < .005 ? 4 : 3) + " A/día";

// ---------- estadística
function lgamma(x) {
  const c = [76.18009172947146, -86.50532032941677, 24.01409824083091, -1.231739572450155, .1208650973866179e-2, -.5395239384953e-5];
  let y = x, t = x + 5.5; t -= (x + .5) * Math.log(t); let s = 1.000000000190015; for (const v of c) s += v / ++y;
  return -t + Math.log(2.5066282746310005 * s / x);
}
function betacf(a, b, x) {
  const T = 1e-30; let qab = a + b, qap = a + 1, qam = a - 1, c = 1, d = 1 - qab * x / qap; if (Math.abs(d) < T) d = T; d = 1 / d; let h = d;
  for (let m = 1; m <= 300; m++) {
    const m2 = 2 * m; let aa = m * (b - m) * x / ((qam + m2) * (a + m2));
    d = 1 + aa * d; if (Math.abs(d) < T) d = T; c = 1 + aa / c; if (Math.abs(c) < T) c = T; d = 1 / d; h *= d * c;
    aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
    d = 1 + aa * d; if (Math.abs(d) < T) d = T; c = 1 + aa / c; if (Math.abs(c) < T) c = T; d = 1 / d; const del = d * c; h *= del;
    if (Math.abs(del - 1) < 3e-12) break;
  }
  return h;
}
function ibeta(x, a, b) {
  if (x <= 0) return 0; if (x >= 1) return 1;
  const bt = Math.exp(lgamma(a + b) - lgamma(a) - lgamma(b) + a * Math.log(x) + b * Math.log(1 - x));
  return x < (a + 1) / (a + b + 2) ? bt * betacf(a, b, x) / a : 1 - bt * betacf(b, a, 1 - x) / b;
}
/** p de dos colas de una t de Student. */
const pT = (t, df) => (!isFinite(t) ? 0 : df > 0 ? ibeta(df / (df + t * t), df / 2, .5) : 1);
function tCrit(df) { let lo = 1, hi = 60; for (let i = 0; i < 60; i++) { const m = (lo + hi) / 2; if (pT(m, df) > .05) lo = m; else hi = m; } return (lo + hi) / 2; }
const conf = (p) => { const c = 1 - p; return c >= .999 ? "más de 99.9 %" : c >= .99 ? num(c * 100, 1) + " %" : num(c * 100, 0) + " %"; };
function welch(a, b) {
  if (a.length < 2 || b.length < 2) return null;
  const m = (x) => x.reduce((s, v) => s + v, 0) / x.length, v = (x, mm) => x.reduce((s, y) => s + (y - mm) ** 2, 0) / (x.length - 1);
  const ma = m(a), mb = m(b), va = v(a, ma) / a.length, vb = v(b, mb) / b.length, se = Math.sqrt(va + vb);
  if (!(se > 0)) return { ma, mb, pct: 100 * (mb - ma) / ma, p: mb === ma ? 1 : 0 };
  const t = (mb - ma) / se, df = (va + vb) ** 2 / (va ** 2 / (a.length - 1) + vb ** 2 / (b.length - 1));
  return { ma, mb, pct: 100 * (mb - ma) / ma, p: pT(Math.abs(t), df) };
}

// ---------- clasificación (mismos criterios que Tendencias: tendencia real = señal ÷ ruido de 2× o más)
const RES = {
  sig: ["Tendencia significativa hacia un umbral", "la corriente cambia de verdad y, de seguir así, cruzaría su umbral en 1 año o menos"],
  umb: ["Ya fuera de su rango normal", "el último día ya está en amarillo, rojo o abajo del umbral bajo"],
  no:  ["Sin tendencia significativa", "variación normal del día a día, o una tendencia leve que no llega a un umbral en 1 año"],
  ins: ["Sin datos suficientes", "recién intervenido, pocos días con datos o sin umbrales todavía"],
};
const ORD = ["sig", "umb", "no", "ins"];
function zona(mo, v) {
  if (v == null || mo.am == null) return "";
  return v >= mo.ro ? "rojo" : v >= mo.am ? "amarillo" : mo.ba != null && v <= mo.ba ? "abajo del bajo" : "normal";
}
function analizar(mo) {
  const tr = mo.tr, pts = tr.puntos || [], ult = pts[pts.length - 1];
  mo.ult = ult; mo.zona = zona(mo, ult?.v);
  mo.real = tr.estado === "alza" || tr.estado === "baja";
  mo.malo = !mo.pr ? null : tr.m > 0 ? mo.pr.rojo : mo.pr.bajo;
  mo.nomU = tr.m > 0 ? "rojo" : "bajo"; mo.valU = tr.m > 0 ? mo.ro : mo.ba;
  if (mo.recien) { mo.r = "ins"; mo.etq = "Recién intervenido"; }
  else if (mo.am == null) { mo.r = "ins"; mo.etq = "Sin umbrales todavía"; }
  else if (!tr.ajuste || tr.estado === "pocos") { mo.r = "ins"; mo.etq = "Pocos días con datos"; }
  else if (mo.real && mo.malo && mo.malo.dias != null) { mo.r = "sig"; mo.etq = RES.sig[0]; }
  else if (mo.zona && mo.zona !== "normal") { mo.r = "umb"; mo.etq = RES.umb[0] + " (" + mo.zona + ")"; }
  else { mo.r = "no"; mo.etq = mo.real ? "Tendencia leve, lejos del umbral" : RES.no[0]; }
  if (mo.r === "sig" && mo.zona && mo.zona !== "normal") mo.extra = "ya en " + mo.zona;
  mo.col = mo.r === "sig" ? "sig" : mo.r === "umb" ? "umb" : "";   // solo dos colores: hacia un umbral y ya fuera de rango
  if (tr.ajuste && tr.n >= 3) {
    const y = pts.map((p) => p.v), n = y.length, prom = y.reduce((a, b) => a + b, 0) / n;
    const de = n > 1 ? Math.sqrt(y.reduce((s, x) => s + (x - prom) ** 2, 0) / (n - 1)) : null;
    const k = Math.min(7, Math.floor(n / 3));
    mo.es = { n, prom, de, p: pT(Math.abs(tr.t), n - 2), ic: n > 2 ? tCrit(n - 2) * tr.ee : null, k,
              w: k >= 2 ? welch(y.slice(0, k), y.slice(-k)) : null, cambio: tr.final - tr.inicio };
  }
}
const proyeccion = (mo) => {
  const u = mo.malo, pr = mo.pr;
  if (!u || u.dias == null) return null;
  return { fecha: u.fecha, pronto: u.pronto != null ? suma(pr.ult, u.pronto) : null, tarde: u.tarde != null ? suma(pr.ult, u.tarde) : null, dias: Math.round(u.dias) };
};
const COLOR = { sig: "#b3261e", umb: "#9a6400", "": "#4a4a4a" };
const cls = (c) => (c ? ` class="c-${c}"` : "");
const clsNum = (c) => ` class="num${c ? " c-" + c : " gris"}"`;
const textoRango = (p) => `entre el ${fc(p.pronto)} y el ${p.tarde ? fc(p.tarde) : "más tarde"}`;

// ---------- armado del documento
function cabecera(R, titulo, sub, grande) {
  return `<div class="cab"><div><h1${grande ? "" : ' class="ch"'}>${titulo}</h1><div class="s">${sub}</div></div>
    <div class="der">Datos del <b>${fcA(R.desde)} al ${fcA(R.hasta)}</b>${grande ? `<br>${R.nCal} días (${R.nDatos} con la línea trabajando)<br>Generado el ${R.genTxt} · ${esc(R.equipo)}` : ""}</div></div>`;
}
function pintar(R) {
  R.nCal = Math.round((aF(R.hasta) - aF(R.desde)) / 864e5) + 1;
  R.nDatos = Math.max(0, ...R.motores.map((m) => (m.todos || []).length));
  const g = new Date(R.generado);
  R.genTxt = `${fcA(iso(g))}, ${p2(g.getHours())}:${p2(g.getMinutes())}`;
  for (const mo of R.motores) analizar(mo);
  const orden = [...R.motores].sort((a, b) => ORD.indexOf(a.r) - ORD.indexOf(b.r) || (a.malo?.dias ?? 9e9) - (b.malo?.dias ?? 9e9) || a.t.localeCompare(b.t, "es", { numeric: true }));
  const conFicha = orden.filter((m) => m.real && m.es && (m.r === "sig" || m.r === "umb"));
  const hojas = [];

  // 1. Resumen y hallazgos: UNA tabla con toda la evidencia de cada motor.
  //    Color solo en: franja del motor, último día fuera de rango, proyección al umbral y resultado.
  const gris = (c) => (c ? "" : " gris");
  const CORTO = (mo) => mo.r === "sig" ? "Hacia un umbral" : mo.r === "umb" ? "Fuera de su rango" : mo.r === "ins" ? mo.etq : mo.real ? "Leve, lejos del umbral" : "Sin tendencia";
  const fila = (mo) => {
    const e = mo.es, p = proyeccion(mo), tr = mo.tr;
    if (mo.r === "ins") return `<tr><td><b>${esc(mo.t)}</b><span class="sub">${tr.n} días</span></td><td>${mo.ult ? A(mo.ult.v) : "–"}</td><td colspan="6" class="gris">${
      mo.recien ? `${esc(mo.cambio.tipo)} el ${fc(mo.cambio.fecha)}: ${tr.n} de 7 días después del cambio para poder analizarlo` : mo.am == null ? "El motor todavía no tiene umbrales (aprendiendo)" : `Solo ${tr.n} días con datos (hacen falta 7)`}</td><td class="res ins">${CORTO(mo)}</td></tr>`;
    const zonaCls = mo.zona && mo.zona !== "normal" ? ' class="fuerte"' : "";
    return `<tr><td><b>${esc(mo.t)}</b><span class="sub">${e.n} días · amarillo ${num(mo.am)} · rojo ${num(mo.ro)} A</span></td>
      <td${zonaCls}>${A(mo.ult.v)}<span class="sub">${mo.zona}</span></td>
      <td class="num${gris(mo.real)}">${pc(tr.cambioPct)}<span class="sub">${porDia(tr.m)}</span></td>
      <td class="num${gris(mo.real)}">${conf(e.p)}<span class="sub">${isFinite(tr.t) ? num(Math.abs(tr.t), 1) + "×" : "∞"}</span></td>
      <td class="num">${num(tr.r2, 2)}</td>
      <td class="num${gris(e.w && e.w.p < .05)}">${e.w ? pc(e.w.pct) + `<span class="sub">${num(e.w.ma)} → ${num(e.w.mb)} A</span>` : "–"}</td>
      <td class="num">${mo.fueraRecta.length}</td>
      <td${p ? ' class="fuerte"' : ""}>${p ? `${mo.nomU} (${num(mo.valU)} A) ≈ ${fc(p.fecha)}<span class="sub">${fc(p.pronto)} – ${p.tarde ? fc(p.tarde) : "más tarde"} · ${p.dias} días</span>` : mo.r === "umb" ? `<b>ya está en ${mo.zona}</b>` : '<span class="gris">no cruza en 1 año</span>'}</td>
      <td class="res ${mo.col || mo.r}">${CORTO(mo)}${mo.extra ? `<span class="sub">${mo.extra}</span>` : ""}</td></tr>`;
  };
  // Conclusión: un renglón corto por motor (así cabe en la primera hoja aunque sean varios)
  const conclusion = orden.filter((m) => m.r === "sig").map((mo) => { const e = mo.es, p = proyeccion(mo);
    return `<b>${esc(mo.t)}</b>: ${mo.tr.m > 0 ? "subió" : "bajó"} ${num(Math.abs(mo.tr.cambioPct), 1)} % en ${R.nCal} días · tendencia significativa (${conf(e.p)})` +
      (e.w ? ` · últimos ${e.k} días ${pc(e.w.pct)} contra los primeros` : "") + ` · de mantenerse, cruzaría su umbral ${mo.nomU} ${textoRango(p)}.`; });
  for (const mo of orden.filter((m) => m.r === "umb")) conclusion.push(`<b>${esc(mo.t)}</b>: ya está en ${mo.zona} (${A(mo.ult.v)}).`);
  const nNo = orden.filter((m) => m.r === "no").length;
  if (nNo) conclusion.push(`<span class="gris">En ${nNo} ${nNo === 1 ? "motor" : "motores"} no hay evidencia de un cambio que ${nNo === 1 ? "lo lleve a su umbral" : "los lleve a sus umbrales"} en el próximo año.</span>`);
  hojas.push(cabecera(R, "Reporte de motores · Conveyor", "Phoenix · comportamiento de la corriente de cada motor · regresión lineal sobre los días con datos · confianza 95 %", true) +
    `<div class="resumen">${ORD.map((k) => { const xs = orden.filter((m) => m.r === k);
      return `<div class="t-${k}"><div class="l">${RES[k][0]}</div><div class="d">${RES[k][1]}</div><div class="v">${xs.length}</div><div class="n">${xs.map((x) => esc(x.t)).join(", ") || "—"}</div></div>`; }).join("")}</div>
    <h2>Hallazgos por motor</h2>
    <table><thead><tr><th>Motor</th><th>Último día</th><th class="num">Cambio en el periodo<span class="sub">pendiente</span></th>
      <th class="num">Confianza de tendencia<span class="sub">señal ÷ ruido</span></th><th class="num">R²</th><th class="num">Últimos vs primeros 7 días<span class="sub">promedios</span></th><th class="num">Días atípicos</th>
      <th>Proyección al umbral<span class="sub">rango de 95 %</span></th><th>Resultado</th></tr></thead><tbody>${orden.map(fila).join("")}</tbody></table>
    <p class="nota" style="margin-top:4px">En «Resultado», <span class="c-sig">rojo</span> = tendencia significativa hacia un umbral y <span class="c-umb">ámbar</span> = ya fuera de su rango.
      En gris: lo que no es estadísticamente significativo. Intervalos de confianza y promedios por semana: en la hoja de cada motor.</p>
    ${conclusion.length ? `<div class="texto"><b>Conclusión estadística</b><ul class="concl">${conclusion.map((x) => `<li>${x}</li>`).join("")}</ul></div>` : ""}
    ${R.opciones.algunos ? '<p class="nota" style="margin-top:6px">Este reporte incluye solo los motores escogidos.</p>' : ""}`);
  // 2. Gráfica: cambio de la corriente de cada motor en el periodo
  const conBarra = orden.filter((m) => m.es && m.r !== "ins");
  if (conBarra.length) hojas.push(cabecera(R, "Cambio de la corriente en el periodo, por motor", "Según la línea de tendencia, del primer al último día del periodo") +
    `<div class="lienzo3"><canvas id="g-cambio"></canvas></div>
     <p class="nota" style="margin-top:6px"><span class="c-sig">Rojo</span>: cambio significativo (señal ÷ ruido de 2× o más, ~95 %) que lleva al motor hacia su umbral en 1 año o menos ·
       <span class="c-umb">ámbar</span>: ya fuera de su rango · <b>gris</b>: sin tendencia hacia un umbral o no se distingue de la variación normal del día a día.</p>`);

  // 2b. Picos y variabilidad (nuevo; no cambia nada de lo anterior)
  const picos = R.picos && !R.picosError ? R.picos : null;
  if (picos) picos.motores.forEach(clasPicos);
  const pmDe = (codigo) => picos?.motores.find((x) => x.codigo === codigo) || null;
  const conPicos = [], conDesde = [];
  if (picos && R.opciones.picos) hojas.push(paginaPicos(R));

  // 3. Una hoja por motor con tendencia significativa
  if (R.opciones.fichas) for (const [i, mo] of conFicha.entries()) {
    const e = mo.es, tr = mo.tr, p = proyeccion(mo);
    const ev = [`La corriente ${tr.m > 0 ? "subió" : "bajó"} de ${A(tr.inicio)} a ${A(tr.final)} (<b>${pc(tr.cambioPct)}</b>) en ${R.nCal} días.`,
      `La tendencia es <b>significativa con ${conf(e.p)} de confianza</b>: la pendiente es ${isFinite(tr.t) ? num(Math.abs(tr.t), 1) : "∞"} veces su error (con 2 veces ya es 95 %).`];
    if (e.w) ev.push(`Los últimos ${e.k} días promedian ${A(e.w.mb)} contra ${A(e.w.ma)} de los primeros ${e.k} (${pc(e.w.pct)}); la diferencia es ${e.w.p < .05 ? `<b>significativa (${conf(e.w.p)})</b>` : "no significativa"}.`);
    ev.push(`La tendencia explica el ${num(tr.r2 * 100, 0)} % de la variación diaria (R²); ${mo.fueraRecta.length ? `${mo.fueraRecta.length} días atípicos (${mo.fueraRecta.map((x) => dc(x.dia)).join(", ")}) no se usaron` : "ningún día atípico: no se debe a un pico aislado"}.`);
    ev.push(p ? `De mantenerse, cruzaría su umbral ${mo.nomU} (${A(mo.valU)}) <b>${textoRango(p)}</b> (95 %; estimado ${fc(p.fecha)}).` : `El último día ya está en <b>${mo.zona}</b> (${A(mo.ult.v)}).`);
    hojas.push(cabecera(R, `${esc(mo.t)} · evidencia`, "Corriente promedio en marcha de cada día · tendencia · banda de ruido · proyección") +
      `<div class="ficha"><div>
        <div style="display:flex;justify-content:space-between;align-items:baseline;gap:10px"><h3>${esc(mo.t)}</h3><span class="fuerte">${mo.etq}</span></div>
        <dl class="kv"><dt>Último día (${dc(mo.ult.dia)})</dt><dd>${A(mo.ult.v)} · ${mo.zona}</dd>
          <dt>Umbrales${mo.fase ? " (" + esc(mo.fase) + ")" : ""}</dt><dd>amarillo ${A(mo.am)} · rojo ${A(mo.ro)}${tr.m < 0 && mo.ba != null ? " · bajo " + A(mo.ba) : ""}</dd>
          <dt>Días analizados</dt><dd>${e.n} (${R.nCal} de calendario)</dd><dt>Promedio ± desviación</dt><dd>${num(e.prom)} ± ${num(e.de)} A</dd>
          <dt>Pendiente</dt><dd>${porDia(tr.m)} ± ${num(e.ic, 4)} (IC 95 %)</dd><dt>R²</dt><dd>${num(tr.r2, 2)}</dd>
          <dt>Señal ÷ ruido</dt><dd>${isFinite(tr.t) ? num(Math.abs(tr.t), 1) + "×" : "∞"}</dd>
          <dt>Último mantenimiento</dt><dd>${mo.cambio ? esc(mo.cambio.tipo) + " · " + fc(mo.cambio.fecha) + " (la tendencia empieza después)" : "sin registro que reinicie la tendencia"}</dd></dl>
        <div class="caja" style="margin-top:9px"><b>Evidencia</b><ol class="ev">${ev.map((x) => `<li>${x}</li>`).join("")}</ol></div></div>
       <div><div class="lienzo"><canvas id="g-m${i}"></canvas></div>
        <table style="margin-top:7px"><thead><tr><th>Semana</th><th class="num">Días</th><th class="num">Promedio</th><th class="num">Desv.</th><th class="num">Contra la 1.ª semana</th><th style="width:32%"></th></tr></thead><tbody>${semanas(tr.puntos)}</tbody></table>
        <p class="nota" style="margin-top:3px">Puntos: cada día · línea de color: tendencia significativa · franja: ruido (±1 desviación) · punteada: proyección · líneas discontinuas: umbrales (amarillo y rojo)${mo.antes.length ? " · puntos claros: antes del último mantenimiento (no cuentan)" : ""}.</p></div></div>`);
    const pm = picos && R.opciones.picos ? pmDe(mo.codigo) : null;     // su hoja de picos y variabilidad, justo después
    if (pm) { hojas.push(paginaMotorPicos(R, pm, conPicos.length)); conPicos.push(pm); }
    if (R.opciones.desde && mo.desde) { hojas.push(paginaDesde(R, mo, conDesde.length)); conDesde.push(mo); }   // y la tendencia desde un cambio
  }
  // motores sin hoja de evidencia pero con picos o variabilidad que importan
  if (picos && R.opciones.picos) for (const pm of picos.motores)
    if (!conPicos.includes(pm) && (pm.res[0] === "sig" || pm.res[0] === "umb")) { hojas.push(paginaMotorPicos(R, pm, conPicos.length)); conPicos.push(pm); }
  // tendencia desde un cambio de los motores que no tienen hoja de evidencia
  if (R.opciones.desde) for (const mo of orden) if (mo.desde && !conDesde.includes(mo)) { hojas.push(paginaDesde(R, mo, conDesde.length)); conDesde.push(mo); }
  // efecto de los cambios de la bitácora (corriente, variabilidad y picos)
  const efectosNuevos = !!(picos && R.opciones.bitacora);
  if (efectosNuevos) hojas.push(...paginasEfectos(R));

  // 4. Sin tendencia, bitácora, método
  const resto = orden.filter((m) => !conFicha.includes(m));
  const bit = R.opciones.bitacora ? filasBitacora(R) : "";
  const partes = [];
  if (resto.length) partes.push(`<h2 style="margin-top:0">Sin tendencia significativa o sin datos suficientes</h2><table><thead><tr><th>Motor</th><th class="num">Promedio</th><th class="num">Confianza</th><th>Resultado</th></tr></thead><tbody>${
    resto.map((mo) => `<tr><td><b>${esc(mo.t)}</b></td><td class="num">${mo.es ? A(mo.es.prom) : "–"}</td><td class="num${mo.real && mo.r !== "ins" ? "" : " gris"}">${mo.es && mo.r !== "ins" ? conf(mo.es.p) : "–"}</td><td>${
      mo.r === "ins" ? mo.etq : !mo.real ? "Variación normal (no significativa)" : "Tendencia significativa que no cruza un umbral en 1 año"}</td></tr>`).join("")}</tbody></table>`);
  if (R.opciones.bitacora && !efectosNuevos) partes.push(`<h2${resto.length ? "" : ' style="margin-top:0"'}>Efecto de los mantenimientos registrados (bitácora)</h2>${bit ||
    '<p class="gris">No hay mantenimientos registrados en el periodo.</p>'}${bit ? '<p class="nota" style="margin-top:4px">Antes = hasta 5 días con datos antes del cambio; después = hasta 5 días después. Si la diferencia es significativa, el cambio de la corriente no se explica por la variación normal.</p>' : ""}`);
  const metodo = !R.opciones.metodo ? "" : `<h2 style="margin-top:0">Método</h2><div class="caja">
    <b>Datos:</b> corriente promedio en marcha de cada día de producción (07:00 a 07:00), de la telemetría. Solo cuentan los días con ${R.minHoras} h o más en marcha. Umbrales: los vigentes de cada motor.<br>
    <b>Tendencia:</b> regresión lineal por mínimos cuadrados sobre los días con datos. <b>Pendiente ± IC 95 %</b> = pendiente ± t(n−2) × su error estándar.<br>
    <b>Confianza de tendencia</b> = 1 − p de la prueba t de la pendiente. Se considera significativa con señal ÷ ruido de 2× o más (~95 %), igual que la pestaña Tendencias.<br>
    <b>R²:</b> parte de la variación diaria que explica la tendencia. <b>Primeros vs últimos días:</b> promedio de los primeros 7 días contra los últimos 7, prueba t de Welch.<br>
    <b>Día atípico:</b> a más de 3 desviaciones de la tendencia; no se usa para la tendencia ni la proyección.<br>
    <b>Proyección:</b> (umbral − valor de la tendencia el último día) ÷ pendiente, pasado a días de calendario con los días que trabajó la línea. El rango usa la pendiente ± 2 errores (~95 %).<br>
    <b>Bitácora:</b> si un mantenimiento reinicia la tendencia, el análisis de ese motor empieza el día de producción siguiente y necesita 7 días.<br>
    <b>Supuesto de la proyección:</b> el motor sigue trabajando en las mismas condiciones.${R.opciones.desde ? `<br>
    <b>Tendencia desde un cambio:</b> la misma regresión, solo con los días después del cambio (hasta el siguiente cambio de ese motor); «antes» = desde el cambio anterior. Es adicional: la predicción oficial no cambia.` : ""}${picos ? `<br>
    <b>Variabilidad y picos:</b> desviación estándar de la corriente en marcha (lecturas de cada segundo, ponderada por tiempo, sin el arranque), pico en marcha, pico de arranque y minutos arriba del amarillo.<br>
    <b>Efecto de los cambios:</b> 14 días antes contra 14 después (Welch) y salto por serie de tiempo interrumpida; «tuvo efecto» si coinciden y hay 7 días o más después.` : ""}</div>
    <h2>Resultados posibles</h2><table><tbody>${ORD.map((k) => `<tr><td class="res ${k}" style="width:42%">${RES[k][0]}</td><td>${RES[k][1]}</td></tr>`).join("")}</tbody></table>`;
  if (partes.length || metodo)
    hojas.push(cabecera(R, efectosNuevos ? "Otros motores · método" : "Otros motores · efecto de los mantenimientos · método", "") + `<div class="dos"><div>${partes.join("")}</div><div>${metodo}</div></div>`);

  $("reporte").innerHTML = hojas.map((h) => `<section class="hoja">${h}</section>`).join("");
  document.title = `Reporte_motores_Conveyor_${R.desde}_a_${R.hasta}`;   // nombre que propone "Guardar como PDF"
  graficas(R, conBarra, conFicha);
  if (picos) graficasPicos(R, conPicos);
  if (conDesde.length) graficasDesde(R, conDesde);
}

// ===================== tendencia desde un cambio (calculada en la página con los mismos cálculos de Tendencias) =====================
const kDe = (tr) => { const p = tr.puntos || []; const span = p.length > 1 ? (aF(p[p.length - 1].dia) - aF(p[0].dia)) / 864e5 : 0; return p.length > 1 && span > 0 ? span / (p.length - 1) : 1; };
const sem = (tr) => (tr.m == null ? "–" : (tr.m >= 0 ? "+" : "−") + num(Math.abs(tr.m / kDe(tr) * 7), 2) + " A por semana");
function paginaDesde(R, mo, i) {
  const X = mo.desde, a = X.antes, d = X.desde, c = X.cambio;
  const est = (tr) => { if (!tr.ajuste) return "–"; const n = tr.n, p = pT(Math.abs(tr.t), n - 2), ic = n > 2 ? tCrit(n - 2) * tr.ee : null;
    return `${porDia(tr.m)} ± ${num(ic, 4)} · ${pDe(p)}${n < 7 ? " · pocos días" : tr.estado === "plana" ? " · no significativa" : ""}`; };
  const llegaR = (u, antes) => { if (!u || mo.ro == null) return "–"; if (u.ya) return antes ? "ya estaba en rojo" : "ya está en rojo"; if (u.nunca) return "no se acerca"; if (u.masDeUnAnio) return "más de 1 año";
    return antes ? (X.ultimo && u.fecha <= X.ultimo ? `ya estaría en rojo (≈ ${fc(u.fecha)})` : `≈ ${fc(u.fecha)}`) : `≈ ${fc(u.fecha)} (~${Math.round(u.dias)} días)`; };
  const oficial = mo.recien ? "recién intervenido" : llegaR(mo.pr?.rojo);
  const real = (tr) => tr.ajuste && tr.n >= 7 && tr.estado !== "plana" && tr.estado !== "pocos";
  let lect = `Después de «${esc(c.tipo)}» (${fc(X.dc)}) `;
  if (d.n < 7) lect += `solo hay ${d.n} días con datos: el resultado es preliminar.`;
  else if (!real(d)) lect += `la corriente no tiene una tendencia significativa (promedio ${A(d.promedio)}).`;
  else if (real(a) && a.m > 0 && d.m > 0) { const r = a.m / d.m; lect += r >= 1.2 ? `la corriente sube <b>${num(r, 1)} veces más lento</b> (${sem(d)} contra ${sem(a)}).` : r <= .83 ? `la corriente sube <b>${num(1 / r, 1)} veces más rápido</b> (${sem(d)} contra ${sem(a)}).` : `la corriente sube casi al mismo ritmo (${sem(d)}).`; }
  else lect += `la corriente ${d.m > 0 ? "sube" : "baja"} ${sem(d).replace(/^[+−]/, "")}.`;
  if (X.prD?.rojo && !X.prD.rojo.nunca && !X.prD.rojo.ya) lect += ` Contando desde el cambio llegaría a rojo ${llegaR(X.prD.rojo)}; la predicción oficial dice ${oficial}${!c.reinicia && mo.cambio?.id !== c.id ? " porque también cuenta los días de antes" : ""}.`;
  if (X.sig) lect += ` Hubo otro cambio el ${fc(X.sig)}: se cuenta hasta ahí y no se proyecta.`;
  return cabecera(R, `${esc(mo.t)} · tendencia desde un cambio`, "Se agrega a la predicción oficial, que no cambia · solo los días después del cambio") +
    `<div class="ficha"><div>
      <dl class="kv"><dt>Cambio</dt><dd>${fc(X.dc)} · ${esc(c.tipo)}${c.todaLinea ? " (toda la línea)" : ""}</dd>
        <dt>Reinicia la tendencia</dt><dd>${c.reinicia ? "Sí" : "No (solo anotado)"}</dd>
        <dt>Antes (${a.n} días)</dt><dd>${est(a)}</dd><dt>Desde el cambio (${d.n} días)</dt><dd>${est(d)}</dd>
        <dt>Ritmo</dt><dd>${a.ajuste ? sem(a) : "–"} → <b>${d.ajuste ? sem(d) : "–"}</b></dd>
        <dt>Rojo con la oficial</dt><dd>${oficial}</dd><dt>Rojo con el ritmo de antes</dt><dd>${llegaR(X.prA?.rojo, true)}</dd>
        <dt>Rojo desde el cambio</dt><dd>${X.sig ? "no se proyecta" : d.n < 7 ? "preliminar" : llegaR(X.prD?.rojo)}</dd></dl>
      <div class="caja" style="margin-top:9px">${lect}</div></div>
     <div><div class="lienzo"><canvas id="g-d${i}"></canvas></div>
      <p class="nota" style="margin-top:3px">Gris = antes del cambio y su tendencia (punteada) · negro = desde el cambio · línea de color = tendencia desde el cambio y su proyección · líneas discontinuas = umbrales amarillo y rojo · línea vertical = el cambio.</p></div></div>`;
}
function graficasDesde(R, lista) {
  const OSC = "#4a4a4a", GRIS = "#bdbdbd";
  lista.forEach((mo, i) => {
    const X = mo.desde, a = X.antes, d = X.desde, cv = $("g-d" + i); if (!cv) return;
    const prev = X.antesTodos || [], pts = d.puntos || [];
    const et = [...prev.map((x) => dc(x.dia)), ...pts.map((x) => dc(x.dia))], P = prev.length, nul = (k) => new Array(k).fill(null);
    const vAntes = [...prev.map((x) => x.v), ...nul(pts.length)], vDesde = [...nul(P), ...pts.map((x) => x.v)];
    const pos = Object.fromEntries((a.puntos || []).map((q, j) => [q.dia, j]));
    const tAntes = [...prev.map((q) => (a.ajuste && q.dia in pos ? a.ajuste[pos[q.dia]] : null)), ...nul(pts.length)];
    const tDesde = [...nul(P), ...(d.ajuste || nul(pts.length))];
    const u = X.prD?.rojo, real = d.ajuste && d.n >= 7 && d.estado !== "plana" && d.estado !== "pocos" && !X.sig;
    const ext = real ? Math.min(90, Math.max(8, Math.ceil((u?.slots || 8) * 1.1) + 2)) : 0, k = kDe(d), ult = pts.length ? pts[pts.length - 1].dia : null;
    const fut = [...nul(P + pts.length - 1), d.final];
    for (let j = 1; j <= ext; j++) { et.push(dc(suma(ult, Math.round(j * k)))); vAntes.push(null); vDesde.push(null); tAntes.push(null); tDesde.push(null); fut.push(d.b + d.m * (d.n - 1 + j)); }
    const lin = (v, c) => ({ data: et.map(() => v), borderColor: c, borderWidth: 1.1, borderDash: [5, 3], pointRadius: 0 });
    new Chart(cv, { type: "line",
      data: { labels: et, datasets: [
        { data: vAntes, borderColor: GRIS, backgroundColor: GRIS, borderWidth: 1.2, pointRadius: 1.6 },
        { data: tAntes, borderColor: "#9a9a9a", borderWidth: 1.4, borderDash: [4, 3], pointRadius: 0, spanGaps: true },
        { data: vDesde, borderColor: OSC, backgroundColor: OSC, borderWidth: 1.4, pointRadius: 1.8 },
        { data: tDesde, borderColor: COLOR.sig, borderWidth: 1.8, pointRadius: 0 },
        ...(ext ? [{ data: fut, borderColor: COLOR.sig, borderWidth: 1.6, borderDash: [3, 3], pointRadius: 0 }] : []),
        ...(mo.am != null ? [lin(mo.am, "#9a7b1f"), lin(mo.ro, "#8b1a1a")] : []),
      ] },
      options: { animation: false, maintainAspectRatio: false, plugins: { legend: { display: false }, tooltip: { enabled: false } },
        scales: { x: { ticks: { maxTicksLimit: 8, font: { size: 8 }, maxRotation: 0 }, grid: { display: false } },
                  y: { ticks: { font: { size: 8 }, callback: (v) => num(v, 1) + " A" }, grid: { color: "#ececec" } } } },
      plugins: [{ id: "cambio", afterDatasetsDraw(ch) { if (!P) return; const { ctx, chartArea: ar, scales: { x } } = ch, px = (x.getPixelForValue(P - 1) + x.getPixelForValue(P)) / 2;
        ctx.save(); ctx.strokeStyle = "#6b4fd8"; ctx.setLineDash([4, 3]); ctx.beginPath(); ctx.moveTo(px, ar.top); ctx.lineTo(px, ar.bottom); ctx.stroke(); ctx.restore(); } }] });
  });
}

// ===================== picos y variabilidad (datos de picos.js, calculados en la página) =====================
// Color solo en «Resultado»: rojo = variabilidad que sube de forma significativa y 25 % o más; ámbar = minutos arriba
// del amarillo. Los aumentos pequeños (significativos pero de menos de 25 %) van en negro, sin color.
function clasPicos(pm) {
  const tr = pm.tr || {}, n = tr.n || 0;
  pm.p = n > 2 && isFinite(tr.t) ? pT(Math.abs(tr.t), n - 2) : n > 2 ? 0 : null;
  pm.ic = n > 2 && tr.ee != null ? tCrit(n - 2) * tr.ee : null;
  pm.pct = pm.w && pm.w.ma > 0 ? 100 * (pm.w.mb - pm.w.ma) / pm.w.ma : null;
  const sig = pm.p != null && pm.p < .05 && tr.m > 0, fuerte = sig && pm.pct != null && Math.round(pm.pct) >= 25, carga = pm.minAmarillo > 0;
  pm.sig = sig; pm.fuerte = fuerte; pm.carga = carga;
  pm.res = fuerte ? ["sig", carga ? "Mucho más irregular y con sobrecargas" : "Mucho más irregular"]
    : carga ? ["umb", sig ? "Sobrecargas · algo más irregular" : "Sobrecargas puntuales"]
    : sig ? ["leve", "Algo más irregular"] : n < 7 ? ["ins", "Pocos días"] : ["no", "Sin cambio"];
  return pm;
}
const pDe = (p) => (p == null || !isFinite(p) ? "–" : p < .001 ? "p < 0.001" : "p = " + num(p, 3));
const mA = (v, d = 1) => num(v * 1000, d);
function paginaPicos(R) {
  const P = R.picos.motores.map(clasPicos);
  const filas = P.map((pm) => `<tr>
    <td><b>${esc(pm.t)}</b><span class="sub">${pm.n} días${pm.segLecturas > 30 ? ` · datos cada ${num(pm.segLecturas, 0)} s` : ""}</span></td>
    <td class="num">${pm.w ? `${mA(pm.w.ma)} → ${mA(pm.w.mb)}<span class="sub">${pc(pm.pct, 0)} · ${pDe(pm.w.p)}</span>` : "–"}</td>
    <td class="num">${pm.tr?.m != null ? `${pm.tr.m >= 0 ? "+" : "−"}${num(Math.abs(pm.tr.m) * 1000, 2)} ± ${pm.ic != null ? num(pm.ic * 1000, 2) : "–"}<span class="sub">${pDe(pm.p)}</span>` : "–"}</td>
    <td class="num">${pm.pmax ? `${A(pm.pmax.pico)}<span class="sub">${num(pm.pmax.pico / pm.pmax.promedio, 1)} × · ${dc(pm.pmax.dia)}</span>` : "–"}</td>
    <td class="num">${pm.amax ? `${A(pm.amax.picoArranque)}<span class="sub">${num(pm.amax.picoArranque / pm.amax.promedio, 1)} × · ${dc(pm.amax.dia)}</span>` : "–"}</td>
    <td class="num">${num(pm.minAmarillo, 1)}</td><td class="num">${pm.eventos.length}</td><td class="num">${pm.arrHora != null ? num(pm.arrHora, 1) : "–"}</td>
    <td class="res ${pm.res[0]}">${pm.res[1]}</td></tr>`).join("");
  const nom = (xs) => xs.map((x) => esc(x.t)).join(", ");
  const fue = P.filter((x) => x.fuerte), leve = P.filter((x) => x.sig && !x.fuerte), sob = P.filter((x) => x.carga), nada = P.filter((x) => x.res[0] === "no");
  const topA = P.filter((x) => x.amax).sort((a, b) => b.amax.picoArranque / b.amax.promedio - a.amax.picoArranque / a.amax.promedio)[0];
  const concl = [];
  if (fue.length) concl.push(`<span class="fuerte">Mucho más irregular</span> (aumento significativo al 95 % y de 25 % o más): ${nom(fue)}. Su corriente corre cada vez menos pareja aunque el promedio del día cambie poco.`);
  if (leve.length) concl.push(`<span class="fuerte">Algo más irregular</span> (significativo, menos de 25 %): ${nom(leve)}.`);
  if (sob.length) concl.push(`<span class="fuerte">Sobrecargas puntuales:</span> ${sob.map((x) => `${esc(x.t)} (${num(x.minAmarillo, 1)} min arriba del amarillo)`).join(", ")}, fuera de los segundos de arranque.`);
  if (topA) concl.push(`<span class="fuerte">Mayor pico de arranque:</span> ${esc(topA.t)}, ${A(topA.amax.picoArranque)} el ${dc(topA.amax.dia)} (${num(topA.amax.picoArranque / topA.amax.promedio, 1)} × su promedio de ese día).`);
  if (nada.length) concl.push(`${nom(nada)}: sin cambio estadísticamente significativo.`);
  return cabecera(R, "Picos y variabilidad de la corriente", "Qué tan pareja corre la corriente de cada motor y sus sobrecargas · lecturas de cada segundo, solo en marcha") + `
    <table><thead><tr><th>Motor</th><th class="num">Variabilidad (mA)<span class="sub">primeros → últimos 7 días</span></th><th class="num">Tendencia de la variabilidad<span class="sub">mA por día ± IC 95 %</span></th>
      <th class="num">Pico en marcha<span class="sub">máximo · veces el promedio</span></th><th class="num">Pico de arranque<span class="sub">máximo · veces el promedio</span></th>
      <th class="num">Min. arriba<span class="sub">del amarillo</span></th><th class="num">Días con<span class="sub">eventos</span></th><th class="num">Arranques<span class="sub">por hora</span></th><th>Resultado</th></tr></thead><tbody>${filas}</tbody></table>
    ${concl.length ? `<div class="texto"><b>Conclusión estadística</b><ul class="concl">${concl.map((x) => `<li>${x}</li>`).join("")}</ul></div>` : ""}
    <p class="nota" style="margin-top:6px"><i>Variabilidad</i> = desviación estándar de la corriente en marcha, sin los primeros segundos de cada arranque. <i>Tendencia</i>: recta por día, con su intervalo de 95 % y su p.
      <i>Primeros → últimos 7 días</i>: prueba de Welch. <i>Evento</i>: día con minutos arriba del amarillo, un pico ≥ 1.4 × el promedio o un arranque ≥ 1.8 × el promedio.
      Solo «Resultado» lleva color: <span class="c-sig">rojo</span> = aumento significativo de 25 % o más; <span class="c-umb">ámbar</span> = sobrecargas arriba del amarillo.</p>`;
}
function paginaMotorPicos(R, pm, i) {
  const ev = pm.eventos.slice(0, 8);
  const que = (r) => [r.minAmarillo > 0 ? `${num(r.minAmarillo, 1)} min arriba del amarillo` : null, r.picoArranque >= 1.8 * r.promedio ? `arranque ${num(r.picoArranque / r.promedio, 1)} × el promedio` : null,
                      r.pico >= 1.4 * r.promedio ? `pico ${num(r.pico / r.promedio, 1)} × en marcha` : null].filter(Boolean).join(" · ");
  const lectura = pm.fuerte || pm.sig
    ? `La variabilidad subió de forma significativa (${pDe(pm.p)}): ${pm.w ? `de ${mA(pm.w.ma, 0)} a ${mA(pm.w.mb, 0)} mA (${pc(pm.pct, 0)})` : ""}. La corriente de este motor corre cada vez menos pareja.`
    : `La variabilidad no muestra un cambio significativo${pm.p != null ? ` (${pDe(pm.p)})` : ""}.`;
  return cabecera(R, `${esc(pm.t)} · picos y variabilidad`, "Complementa la hoja de evidencia del motor: lo que el promedio del día no deja ver") + `
    <div class="ficha fp"><div>
      <dl class="kv">
        <dt>Variabilidad</dt><dd>${pm.w ? `${mA(pm.w.ma, 0)} → ${mA(pm.w.mb, 0)} mA (${pc(pm.pct, 0)})` : "–"}</dd>
        <dt>Tendencia</dt><dd>${pm.tr?.m != null ? `${pm.tr.m >= 0 ? "+" : "−"}${num(Math.abs(pm.tr.m) * 1000, 2)} ± ${pm.ic != null ? num(pm.ic * 1000, 2) : "–"} mA/día · ${pDe(pm.p)}` : "–"}</dd>
        <dt>Pico en marcha</dt><dd>${pm.pmax ? `${A(pm.pmax.pico)} el ${dc(pm.pmax.dia)}` : "–"}</dd>
        <dt>Pico de arranque</dt><dd>${pm.amax ? `${A(pm.amax.picoArranque)} el ${dc(pm.amax.dia)} (${num(pm.amax.picoArranque / pm.amax.promedio, 1)} × el promedio)` : "–"}</dd>
        <dt>Arriba del amarillo</dt><dd>${num(pm.minAmarillo, 1)} min en ${pm.dias.filter((r) => r.minAmarillo > 0).length} días</dd>
        <dt>Arranques</dt><dd>${pm.arrHora != null ? num(pm.arrHora, 1) + " por hora en marcha" : "–"}</dd>
        <dt>Resultado</dt><dd class="res ${pm.res[0]}">${pm.res[1]}</dd>
      </dl>
      <h2>Días con eventos</h2>
      ${ev.length ? `<table><thead><tr><th>Día</th><th class="num">Promedio</th><th class="num">Pico en marcha</th><th class="num">Pico de arranque</th><th class="num">Min. arriba</th></tr></thead>
        <tbody>${ev.map((r) => `<tr><td>${dc(r.dia)}<span class="sub">${que(r)}</span></td><td class="num">${A(r.promedio)}</td><td class="num">${A(r.pico)}</td><td class="num">${A(r.picoArranque)}</td><td class="num">${num(r.minAmarillo, 1)}</td></tr>`).join("")}</tbody></table>`
        : '<p class="gris">Sin eventos en el periodo.</p>'}
      <div class="texto">${lectura}</div>
    </div><div>
      <h2 style="margin-top:0">Variabilidad por día</h2><div class="lienzo2"><canvas id="g-pv${i}"></canvas></div>
      <h2>Picos por día</h2><div class="lienzo2"><canvas id="g-pp${i}"></canvas></div>
      <p class="nota">Puntos = cada día · línea${pm.sig ? " roja" : ""} = tendencia${pm.sig ? " (significativa)" : ""} · negro = pico en marcha · gris claro = pico de arranque · gris = promedio del día · punteado = amarillo.</p>
    </div></div>`;
}
function paginasEfectos(R) {
  const E = R.picos.efectos || [];
  if (!E.length) return [cabecera(R, "Efecto de los cambios de la bitácora", "Corriente, variabilidad y pico en marcha, antes contra después de cada cambio") + '<p class="gris">No hay cambios registrados en el periodo para estos motores.</p>'];
  const res = (m, conRitmo) => `<td class="res ${m.ver.c === "sig" ? "sig" : "no"}">${m.ver.t}${conRitmo && m.ritmo?.c === "sig" ? `<span class="sub">${esc(m.ritmo.t)}</span>` : ""}</td>`;
  const ritmo = (m) => { const r = m.ritmo; if (!r || r.c === "faltan") return '<span class="gris">faltan días</span>';
    const d = m.f > 1 ? 1 : Math.abs(r.a * 7) < .05 ? 3 : 2, v = (x) => (x >= 0 ? "+" : "−") + num(Math.abs(x * 7 * m.f), d);
    return `${v(r.a)} → ${v(r.d)} ${m.u}/sem<span class="sub">${r.c === "sig" ? r.t.replace("Ritmo: ", "") : "sin cambio claro"} · ${pDe(r.p)}</span>`; };
  const fmt = (m, v) => (v == null || !isFinite(v) ? "–" : num(v * m.f, m.u === "A" && Math.abs(v) < .1 ? 3 : m.dec) + " " + m.u);
  const salto = (m) => (m.s && isFinite(m.s.salto) ? `${m.s.salto >= 0 ? "+" : "−"}${fmt(m, Math.abs(m.s.salto))}${m.w?.ma ? ` (${pc(100 * m.s.salto / m.w.ma, 1)})` : ""}` : "–");
  const filas = E.map((e) => { const [co, va, pi] = e.medidas; return fila1(e, co, va, pi); });
  function fila1(e, co, va, pi) {
    return `<tr><td>${fc(e.d0)}</td><td>${esc(e.t)}${e.todaLinea ? '<span class="sub">toda la línea</span>' : ""}</td><td>${esc(e.cambio.tipo)}<span class="sub">${e.cambio.reinicia ? "reinicia la tendencia" : "solo anotado"} · ${e.nA} → ${e.nD} días</span></td>
      <td class="num">${co.w ? `${fmt(co, co.w.ma)} → ${fmt(co, co.w.mb)}<span class="sub">${pDe(co.w.p)}</span>` : "–"}</td>
      <td class="num">${salto(co)}<span class="sub">${co.s ? pDe(co.s.p) : ""}</span></td>
      <td class="num">${va.w && va.w.ma ? pc(100 * (va.w.mb - va.w.ma) / va.w.ma, 0) + `<span class="sub">${va.ver.t}</span>` : "–"}</td>
      <td class="num">${pi.w && pi.w.ma ? pc(100 * (pi.w.mb - pi.w.ma) / pi.w.ma, 0) + `<span class="sub">${pi.ver.t}</span>` : "–"}</td>${res(co, true)}</tr>`; }
  const trozos = [];
  for (let i = 0; i < filas.length; i += 9) trozos.push(filas.slice(i, i + 9));
  const hojas = trozos.map((tz, i) => cabecera(R, "Efecto de los cambios de la bitácora" + (trozos.length > 1 ? ` (${i + 1} de ${trozos.length})` : ""), "Antes contra después de cada cambio, reinicie o no la tendencia · corriente, variabilidad y pico en marcha") + `
    <table><thead><tr><th>Fecha</th><th>Motor</th><th>Qué se hizo</th><th class="num">Corriente<span class="sub">antes → después</span></th><th class="num">Salto en la recta<span class="sub">corriente, sin la tendencia</span></th>
      <th class="num">Variabilidad</th><th class="num">Pico en marcha</th><th>Resultado (corriente)</th></tr></thead><tbody>${tz.join("")}</tbody></table>` + (i < trozos.length - 1 ? "" : `
    <div class="texto" style="margin-top:6px">«Antes» y «después» = hasta 14 días de cada lado; el día del cambio no cuenta y no se cruza otro cambio del mismo motor. Promedios: prueba de Welch.
      Salto en la recta: serie de tiempo interrumpida (descuenta lo que ya venía subiendo o bajando). <b>«Tuvo efecto»</b> = salto real (p &lt; 0.05) en la misma dirección que el promedio ·
      <b>«Se debe a la tendencia»</b> = solo cambió el promedio · <b>«Preliminar»</b> = menos de 7 días después. <b>Ritmo</b> = si cambió la pendiente (cambio de pendiente de la misma serie, p &lt; 0.05, con 5 días o más después). Indica que algo cambió en esa fecha, no que el cambio sea la causa.</div>`));
  // detalle con gráficas: primero los que tuvieron efecto, luego los de un solo motor; máximo 8 (2 por hoja)
  const det = [...E].map((e, k) => ({ e, k })).filter(({ e }) => e.nA >= 2 && e.nD >= 2)
    .sort((a, b) => (b.e.medidas.some((m) => m.ver.c === "sig") - a.e.medidas.some((m) => m.ver.c === "sig")) || (a.e.todaLinea - b.e.todaLinea)).slice(0, 8);
  for (let i = 0; i < det.length; i += 2) {
    hojas.push(cabecera(R, "Efecto de los cambios · detalle", "Días de antes (gris) y de después (negro), alineados en el día del cambio") +
      det.slice(i, i + 2).map(({ e, k }) => `<h2 style="margin-top:${i % 2 ? 4 : 2}px">${fc(e.d0)} · ${esc(e.cambio.tipo)} · ${esc(e.t)} <span class="gris" style="text-transform:none;letter-spacing:0;font-weight:400">· ${e.cambio.reinicia ? "reinicia la tendencia" : "solo anotado"} · ${e.nA} días antes, ${e.nD} después</span></h2>
        <div class="tres">${e.medidas.map((m, j) => `<div><div class="nota" style="font-weight:600;color:#1f1f1f">${m.nombre}</div><div class="lienzo4"><canvas id="g-ef${k}_${j}"></canvas></div></div>`).join("")}</div>
        <table style="margin-top:3px"><thead><tr><th>Medida</th><th class="num">Antes</th><th class="num">Después</th><th class="num">Cambio</th><th class="num">p<span class="sub">promedios</span></th><th class="num">Salto en la recta</th><th class="num">p<span class="sub">salto</span></th><th>Resultado</th><th>Ritmo<span class="sub">por semana: antes → después</span></th></tr></thead><tbody>
        ${e.medidas.map((m) => `<tr><td>${m.nombre}</td><td class="num">${m.w ? fmt(m, m.w.ma) : "–"}</td><td class="num">${m.w ? fmt(m, m.w.mb) : "–"}</td><td class="num">${m.w && m.w.ma ? pc(100 * (m.w.mb - m.w.ma) / m.w.ma, 0) : "–"}</td>
          <td class="num">${m.w ? pDe(m.w.p).replace("p = ", "").replace("p ", "") : "–"}</td><td class="num">${salto(m)}</td>
          <td class="num">${m.s ? pDe(m.s.p).replace("p = ", "").replace("p ", "") : "–"}</td>${res(m)}<td>${ritmo(m)}</td></tr>`).join("")}</tbody></table>`).join(""));
  }
  R._detEfectos = det;
  return hojas;
}
function graficasPicos(R, listaMotores) {
  const OSC = "#4a4a4a", GRIS = "#c4c4c4", ROJO = COLOR.sig;
  const opt = (fy) => ({ animation: false, maintainAspectRatio: false, plugins: { legend: { display: false }, tooltip: { enabled: false } },
    scales: { x: { ticks: { maxTicksLimit: 8, font: { size: 8 }, maxRotation: 0 }, grid: { display: false } }, y: { ticks: { font: { size: 8 }, callback: fy }, grid: { color: "#ececec" } } } });
  listaMotores.forEach((pm, i) => {
    const l = pm.dias, lab = l.map((r) => dc(r.dia));
    if ($("g-pv" + i)) new Chart($("g-pv" + i), { type: "line", data: { labels: lab, datasets: [
      { data: l.map((r) => r.desviacion * 1000), borderColor: GRIS, backgroundColor: OSC, borderWidth: 1, pointRadius: 1.8 },
      ...(pm.tr?.ajuste ? [{ data: pm.tr.ajuste.map((v) => v * 1000), borderColor: pm.sig ? ROJO : OSC, borderWidth: 1.6, pointRadius: 0 }] : [])] }, options: opt((v) => v + " mA") });
    const am = l.map((r) => r.amarillo).find((v) => v != null);
    if ($("g-pp" + i)) new Chart($("g-pp" + i), { type: "line", data: { labels: lab, datasets: [
      { data: l.map((r) => r.pico), borderColor: OSC, backgroundColor: OSC, borderWidth: 1.2, pointRadius: 1.8 },
      { data: l.map((r) => r.picoArranque), borderColor: "#9a9a9a", backgroundColor: "#9a9a9a", borderWidth: 1.2, pointRadius: 1.8 },
      { data: l.map((r) => r.promedio), borderColor: GRIS, borderWidth: 1.2, pointRadius: 0 },
      ...(am != null ? [{ data: l.map(() => am), borderColor: "#8a8a8a", borderDash: [3, 3], borderWidth: 1, pointRadius: 0 }] : [])] }, options: opt((v) => num(v, 2) + " A") });
  });
  for (const { e, k } of R._detEfectos || []) e.medidas.forEach((m, j) => {
    const cv = $(`g-ef${k}_${j}`); if (!cv || !m.w) return;
    const x = (r) => (aF(r.dia) - aF(e.base)) / 864e5 - e.t0, todos = [...m.a, ...m.b];
    new Chart(cv, { data: { datasets: [
      { type: "scatter", data: todos.map((r) => ({ x: x(r), y: r.v * m.f })), backgroundColor: [...m.a.map(() => GRIS), ...m.b.map(() => OSC)], pointRadius: 2 },
      { type: "line", data: [{ x: x(m.a[0]), y: m.w.ma * m.f }, { x: 0, y: m.w.ma * m.f }], borderColor: "#9a9a9a", borderWidth: 1.4, pointRadius: 0 },
      { type: "line", data: [{ x: 0, y: m.w.mb * m.f }, { x: x(m.b[m.b.length - 1]), y: m.w.mb * m.f }], borderColor: m.ver.c === "sig" ? ROJO : OSC, borderWidth: 1.4, pointRadius: 0 }] },
      plugins: [{ id: "cero", afterDraw(c) { const { ctx, chartArea: ar, scales: { x: sx } } = c, px = sx.getPixelForValue(0); ctx.save(); ctx.strokeStyle = "#8a8a8a"; ctx.setLineDash([3, 3]);
        ctx.beginPath(); ctx.moveTo(px, ar.top); ctx.lineTo(px, ar.bottom); ctx.stroke(); ctx.restore(); } }],
      options: { animation: false, maintainAspectRatio: false, plugins: { legend: { display: false }, tooltip: { enabled: false } },
        scales: { x: { type: "linear", grid: { display: false }, ticks: { font: { size: 8 }, callback: (v) => (v > 0 ? "+" + v : v) } },
                  y: { grid: { color: "#ececec" }, ticks: { maxTicksLimit: 4, font: { size: 8 }, callback: (v) => num(v, m.f > 1 ? 0 : 2) + " " + m.u } } } } });
  });
}

function semanas(pts, color) {
  const g = {};
  for (const p of pts) { const f = aF(p.dia), l = suma(p.dia, -((f.getDay() + 6) % 7)); (g[l] ||= []).push(p.v); }
  const filas = Object.entries(g).sort(), vals = filas.map(([, v]) => v.reduce((a, b) => a + b, 0) / v.length);
  const base = vals[0], mn = Math.min(...vals), mx = Math.max(...vals);
  return filas.map(([l, v], i) => { const de = v.length > 1 ? Math.sqrt(v.reduce((s, x) => s + (x - vals[i]) ** 2, 0) / (v.length - 1)) : null;
    return `<tr><td>${fc(l)} – ${fc(suma(l, 6))}</td><td class="num">${v.length}</td><td class="num"><b>${A(vals[i])}</b></td><td class="num">${de == null ? "–" : "± " + num(de)}</td>
      <td class="num">${i ? pc(100 * (vals[i] - base) / base) : "—"}</td><td><div class="barrita" style="width:${(8 + 92 * (vals[i] - mn) / ((mx - mn) || 1)).toFixed(0)}%"></div></td></tr>`; }).join("");
}

function filasBitacora(R) {
  const filas = [];
  const motor = (codigo) => R.motores.find((m) => m.codigo === codigo);
  const diaProd = (fecha) => { const f = new Date(fecha); f.setHours(f.getHours() - 7); return iso(f); };
  for (const c of R.cambios) {
    const lista = c.motores.includes("*") ? R.motores : c.motores.map(motor).filter(Boolean);
    for (const mo of lista) {
      const dcb = diaProd(c.fecha), todos = mo.todos || [];
      const a = todos.filter((p) => p.dia <= dcb).slice(-5).map((p) => p.v), d = todos.filter((p) => p.dia > dcb).slice(0, 5).map((p) => p.v);
      const w = welch(a, d);
      filas.push(`<tr><td>${fc(c.fecha)}</td><td>${esc(mo.t)}${c.motores.includes("*") ? '<span class="sub">toda la línea</span>' : ""}</td><td>${esc(c.tipo)}${c.reinicia ? "" : '<span class="sub">no reinicia la tendencia</span>'}</td>
        <td class="num">${w ? `${A(w.ma)} → ${A(w.mb)} (${pc(w.pct)})` : '<span class="gris">faltan días antes o después</span>'}</td><td class="num${w && w.p < .05 ? "" : " gris"}">${w ? (w.p < .05 ? `<b>${conf(w.p)} · ${w.mb < w.ma ? "bajó" : "subió"}</b>` : "no significativa") : "–"}</td></tr>`);
    }
  }
  if (!filas.length) return "";
  return `<table><thead><tr><th>Fecha</th><th>Motor</th><th>Qué se hizo</th><th class="num">Corriente antes → después</th><th class="num">Confianza de la diferencia</th></tr></thead><tbody>${filas.join("")}</tbody></table>`;
}

function graficas(R, conBarra, conFicha) {
  const OSC = "#4a4a4a", GRIS = "#c4c4c4", TXT = "#1f1f1f";      // datos en gris oscuro: el color es solo para lo significativo
  Chart.defaults.font.family = '"Segoe UI", Arial, sans-serif'; Chart.defaults.color = "#5f5f5f";
  if (conBarra.length && $("g-cambio")) {
    const vals = conBarra.map((m) => +m.tr.cambioPct.toFixed(1));
    new Chart($("g-cambio"), { type: "bar",
      data: { labels: conBarra.map((m) => m.t), datasets: [{ data: vals, backgroundColor: conBarra.map((m) => (m.col ? COLOR[m.col] : GRIS)), barPercentage: .7 }] },
      options: { indexAxis: "y", animation: false, maintainAspectRatio: false, plugins: { legend: { display: false }, tooltip: { enabled: false } },
        scales: { x: { ticks: { font: { size: 8.5 }, callback: (v) => v + " %" }, grid: { color: "#e6e6e6" } }, y: { ticks: { font: { size: 11 }, color: TXT }, grid: { display: false } } } },
      plugins: [{ id: "valores", afterDatasetsDraw(c) {
        const { ctx } = c, me = c.getDatasetMeta(0); ctx.save(); ctx.font = "600 9px 'Segoe UI', Arial, sans-serif";
        me.data.forEach((b, i) => { const v = vals[i], t = (v > 0 ? "+" : "") + num(v, 1) + " %", w = ctx.measureText(t).width;
          const dentro = v < 0 && Math.abs(b.x - b.base) > w + 10;   // negativo: dentro de la barra, para no tapar el nombre
          ctx.fillStyle = dentro ? "#fff" : TXT; ctx.textAlign = "left";
          ctx.fillText(t, v >= 0 ? b.x + 4 : dentro ? b.x + 5 : b.x - w - 4, b.y + 3); });
        ctx.restore(); } }] });
  }
  conFicha.forEach((mo, i) => {
    const tr = mo.tr, pr = mo.pr, pts = tr.puntos, P = mo.antes.length;
    const et = [...mo.antes.map((x) => dc(x.dia)), ...pts.map((x) => dc(x.dia))];
    const nul = (k) => new Array(k).fill(null);
    const vals = [...nul(P), ...pts.map((x) => x.v)], previos = [...mo.antes.map((x) => x.v), ...nul(pts.length)];
    let aj = [...nul(P), ...tr.ajuste];
    const p = proyeccion(mo), ext = p && pr ? Math.min(Math.round(365 / pr.k), Math.max(10, Math.ceil((mo.malo.slots || 10) * 1.12))) : 10;
    const fut = [...nul(P + tr.n - 1), tr.final];
    const k = pr?.k || 1, ultDia = pts[pts.length - 1].dia;
    for (let j = 1; j <= ext; j++) { et.push(dc(suma(ultDia, Math.round(j * k)))); vals.push(null); previos.push(null); aj.push(null); fut.push(tr.b + tr.m * (tr.n - 1 + j)); }
    const lin = (v, c) => ({ data: et.map(() => v), borderColor: c, borderWidth: 1.1, borderDash: [5, 3], pointRadius: 0 });
    new Chart($("g-m" + i), { type: "line",
      data: { labels: et, datasets: [
        { data: vals, borderColor: OSC, backgroundColor: OSC, borderWidth: 1.4, pointRadius: 1.8 },
        { data: previos, borderColor: GRIS, backgroundColor: GRIS, borderWidth: 1.2, pointRadius: 1.6 },
        { data: aj.map((a) => (a == null ? null : a + tr.sigma)), borderWidth: 0, pointRadius: 0, fill: false },
        { data: aj.map((a) => (a == null ? null : a - tr.sigma)), borderWidth: 0, pointRadius: 0, fill: "-1", backgroundColor: "rgba(31,58,95,.08)" },
        { data: aj, borderColor: COLOR[mo.col], borderWidth: 1.8, pointRadius: 0 },             // tendencia significativa: en color
        { data: fut, borderColor: COLOR[mo.col], borderWidth: 1.8, borderDash: [3, 3], pointRadius: 0 },
        lin(mo.am, "#9a7b1f"), lin(mo.ro, "#8b1a1a"), ...(tr.m < 0 && mo.ba != null ? [lin(mo.ba, "#8b1a1a")] : []),
      ] },
      options: { animation: false, maintainAspectRatio: false, plugins: { legend: { display: false }, tooltip: { enabled: false } },
        scales: { x: { ticks: { maxTicksLimit: 8, font: { size: 8 }, maxRotation: 0 }, grid: { display: false } },
                  y: { ticks: { font: { size: 8 }, callback: (v) => num(v, 1) + " A" }, grid: { color: "#ececec" } } } } });
  });
}

// ---------- datos de la pestaña que lo abrió
const espera = $("espera");
let intentos = 0;
function revisar() {
  const op = window.opener;
  if (!op || op.closed) { espera.classList.add("error"); espera.textContent = "Abre este reporte desde la página: Mantenimiento › Phoenix › Reportes › Generar reporte."; return; }
  let err = null, d = null;
  try { err = op.errorReporte; d = op.datosReporte; } catch { err = "No se pudo leer el reporte de la página."; }
  if (err) { espera.classList.add("error"); espera.textContent = "No se pudo armar el reporte: " + err; return; }
  if (!d) { if (++intentos > 600) { espera.textContent = "La página tardó demasiado: vuelve a intentar."; return; } setTimeout(revisar, 200); return; }
  try {
    pintar(JSON.parse(d));
    espera.hidden = true; $("barra").hidden = false;
  } catch (x) { espera.classList.add("error"); espera.textContent = "No se pudo dibujar el reporte: " + (x.message || x); console.error(x); }
}
// "Descargar PDF": cada hoja se copia como imagen tal como se ve en pantalla y se pone en una hoja carta HORIZONTAL.
// Así no depende de la ventana de impresión (que a veces gira las hojas, como "Microsoft Print to PDF").
async function descargarPdf() {
  const b = $("b-pdf"), msg = $("b-msg"), txt = msg.textContent;
  if (!window.jspdf || !window.html2canvas) { msg.textContent = "No se cargó el generador de PDF: usa «Imprimir» > Guardar como PDF."; return; }
  b.disabled = true;
  try {
    const { jsPDF } = window.jspdf;
    const pdf = new jsPDF({ orientation: "landscape", unit: "in", format: "letter", compress: true });
    const hojas = [...document.querySelectorAll(".hoja")], W = 11, H = 8.5, m = 0.3, pie = 0.3;
    for (let i = 0; i < hojas.length; i++) {
      msg.textContent = `Armando el PDF: hoja ${i + 1} de ${hojas.length}…`;
      const c = await window.html2canvas(hojas[i], { scale: 2, backgroundColor: "#ffffff", logging: false });
      if (i) pdf.addPage("letter", "landscape");
      const r = Math.min((W - 2 * m) / c.width, (H - 2 * m - pie) / c.height), w = c.width * r, h = c.height * r;
      pdf.addImage(c.toDataURL("image/jpeg", 0.92), "JPEG", (W - w) / 2, m, w, h);
      pdf.setFontSize(7); pdf.setTextColor(120);
      pdf.text("KPI Conveyor · Reporte de motores", m + 0.15, H - m);
      pdf.text(`Página ${i + 1} de ${hojas.length}`, W - m - 0.15, H - m, { align: "right" });
    }
    pdf.setProperties({ title: document.title.replace(/_/g, " "), subject: "Reporte de motores · Conveyor", creator: "KPI Conveyor" });
    pdf.save(document.title + ".pdf");
    msg.textContent = `Listo: se descargó «${document.title}.pdf».`;
  } catch (x) {
    console.error(x);
    msg.textContent = "No se pudo armar el PDF (" + (x.message || x) + "). Usa «Imprimir» > Guardar como PDF.";
  } finally { b.disabled = false; setTimeout(() => { if (!b.disabled) msg.textContent = txt; }, 15000); }
}
$("b-pdf").onclick = descargarPdf;
$("b-imprimir").onclick = () => window.print();
$("b-cerrar").onclick = () => window.close();
revisar();
})();
