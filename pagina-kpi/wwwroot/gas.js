/* Pestaña Gas (GAT > Gas): flujo de gas de los quemadores, consumo, costo, gas por pieza e histórico.
   Solo pide datos a /api/gas... y los dibuja; el cálculo está en la base (08_Telemetria_gas.sql).
   Por ahora solo se ve en la compu de la página (config.gas). Usa $, pedir, config, esNum, n0, nf1, css, rgba,
   diaCorto, iso, sumarDias de app.js; hornos.js la abre con window.mostrarGas(). */
(() => {
"use strict";

const el = (tag, clase, texto) => { const e = document.createElement(tag); if (clase) e.className = clase; if (texto != null) e.textContent = texto; return e; };
const hhmm = (ms) => new Date(ms).toLocaleTimeString("es-MX", { hour: "2-digit", minute: "2-digit", hour12: false });
const LOC = "es-MX";
const f0 = new Intl.NumberFormat(LOC, { maximumFractionDigits: 0 });
const f2 = new Intl.NumberFormat(LOC, { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const d0 = new Intl.NumberFormat(LOC, { style: "currency", currency: "MXN", maximumFractionDigits: 0 });
const d2 = new Intl.NumberFormat(LOC, { style: "currency", currency: "MXN", minimumFractionDigits: 2, maximumFractionDigits: 2 });
const ok = (v) => v !== null && v !== undefined && isFinite(v);
const m3 = (v) => (ok(v) ? (Math.abs(v) >= 100 ? f0.format(v) : nf1.format(v)) + " m³" : "–");
const m3h = (v) => (ok(v) ? nf1.format(v) + " m³/h" : "–");
const pesos = (v) => (ok(v) ? (Math.abs(v) >= 1000 ? d0.format(v) : d2.format(v)) : "–");
const pesos2 = (v) => (ok(v) ? d2.format(v) : "–");
const horas = (seg) => (ok(seg) && seg > 0 ? (seg >= 36000 ? f0.format(seg / 3600) : nf1.format(seg / 3600)) + " h" : "–");
const pct = (v) => (ok(v) ? nf1.format(v).replace(/[.,]0$/, "") + " %" : "–");
const COLOR_HORNO = { secado: "--gas-sec", curado: "--gas-cur" };
const colorHorno = (h, i) => css(COLOR_HORNO[h] || ["--gas-cur", "--gas-sec", "--e-horno"][i % 3]);
const TURNOS = { 1: "07:00–16:30", 2: "16:30–01:00", 3: "01:00–07:00" };

// ---------- estado
let gas = null;                 // /api/gas (últimos 7 días): ahora, hoy y turno
let gasRango = null;            // /api/gas?desde&hasta (modo rango)
let modo = "hoy", rango = null, horasSel = 24, serie = null, graf = null;
let agrupar = "semana", hist = null, histGraf = null, precios = null;
let ultimaCarga = 0, ultimaHist = 0, iniciado = false;

async function enviar(url, cuerpo) {
  const r = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(cuerpo) });
  const d = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(d.error || `Error ${r.status}`);
  return d;
}
const visible = () => !$("gas-main").hidden && document.body.classList.contains("en-hornos") && !document.body.classList.contains("en-menu");

// ---------- carga
async function cargar() {
  ultimaCarga = Date.now();
  try {
    gas = await pedir("/api/gas");
    $("gas-error").hidden = true;
    if (modo === "rango" && rango) gasRango = await pedir(`/api/gas?desde=${rango.desde}&hasta=${rango.hasta}`);
    pintar();
  } catch (e) {
    $("gas-error").hidden = false; $("gas-error").textContent = "No se pudo leer el gas: " + e.message;
  }
}
async function cargarSerie() {
  const h = horasSel;
  document.querySelectorAll("#gas-rangos button").forEach((b) => b.classList.toggle("on", +b.dataset.h === h));
  try {
    const s = await pedir(`/api/gas/serie?horas=${h}`);
    if (h !== horasSel) return;
    serie = s; $("gas-graf-error").hidden = true; pintarSerie();
  } catch (e) { $("gas-graf-error").hidden = false; $("gas-graf-error").textContent = "No se pudo leer la gráfica: " + e.message; }
}
async function cargarHist() {
  ultimaHist = Date.now();
  const a = $("gh-desde").value, b = $("gh-hasta").value;
  const q = a && b ? `&desde=${a <= b ? a : b}&hasta=${a <= b ? b : a}` : "";
  try {
    hist = await pedir(`/api/gas/historico?agrupar=${agrupar}${q}`);
    $("gh-error").hidden = true;
    $("gh-desde").value = hist.desde; $("gh-hasta").value = hist.hasta;
    pintarHist();
  } catch (e) { $("gh-error").hidden = false; $("gh-error").textContent = "No se pudo leer el histórico: " + e.message; }
}
async function cargarPrecios() {
  try { precios = await pedir("/api/gas/precios"); pintarPrecios(); }
  catch (e) { $("gp-msg").textContent = e.message; $("gp-msg").className = "nota gas-msg error-texto"; }
}
const recargarTodo = () => { cargar(); cargarSerie(); cargarHist(); cargarPrecios(); };

// ---------- sumas
/** Suma los quemadores de varios días o turnos: [{m3, costo, sinPrecio, gas, sin}] por quemador. */
function sumar(lista, n) {
  const r = Array.from({ length: n }, () => ({ m3: 0, costo: 0, sinPrecio: 0, gas: 0, sin: 0 }));
  for (const q of lista) q.forEach((x, i) => {
    r[i].m3 += x[0] || 0; r[i].gas += x[2] || 0; r[i].sin += x[3] || 0;
    if (ok(x[1])) r[i].costo += x[1]; else r[i].sinPrecio += x[0] || 0;
  });
  return r;
}
const total = (r) => r.reduce((a, x) => ({ m3: a.m3 + x.m3, costo: a.costo + x.costo, sinPrecio: a.sinPrecio + x.sinPrecio, gas: a.gas + x.gas, sin: a.sin + x.sin }),
                              { m3: 0, costo: 0, sinPrecio: 0, gas: 0, sin: 0 });
const costoDe = (t) => (t.m3 > 0 && t.costo === 0 && t.sinPrecio > 0 ? null : t.costo);    // sin ningún precio = "–"
const hoyDe = (d) => (d?.dias || []).find((x) => x.dia === d.hoy);

// ---------- pintar: ahora
function pintar() {
  if (!gas) return;
  const d = gas;
  // barra: colectores y hasta dónde hay datos
  const caidos = (d.colectores || []).filter((c) => c.caido);
  const pill = $("gas-colector");
  pill.className = "pill " + (!d.colectores?.length || caidos.length ? "mal" : "ok");
  pill.lastElementChild.textContent = !d.colectores?.length ? "Sin colectores de los hornos"
    : caidos.length ? `Colector sin latir: máquina ${caidos.map((c) => c.maquina).join(" y ")}` : "Colectores de secado y curado OK";
  const dd = $("gas-datos"); dd.replaceChildren();
  if (d.ultimoDato) {
    const min = Math.max(0, Math.floor((d.ahora - d.ultimoDato) / 60000));
    dd.append("Datos de telemetría hasta ", el("b", null, hhmm(d.ultimoDato)), ` (último lote hace ${min < 1 ? "menos de 1 min" : min + " min"}) · el colector manda cada 10 min`);
  }
  // avisos del cálculo
  const avisos = [];
  if (!d.calculo?.calculadoHasta) avisos.push("La tarea automática todavía no guarda el consumo (corre en DBeaver el script 08_Telemetria_gas.sql). Mientras, se calcula al momento.");
  else if (d.ahora - d.calculo.ultimaCorrida > 3 * 3600e3) avisos.push(`La tarea automática del gas no corre desde ${new Date(d.calculo.ultimaCorrida).toLocaleString(LOC)} (revisa timescaledb_information.job_errors).`);
  if (d.calculo?.ultimoError) avisos.push("Último error de la tarea: " + d.calculo.ultimoError);
  const sinTags = (d.actual || []).map((a, i) => (a && !a.tieneTags ? d.quemadores[i].nombre : null)).filter(Boolean);
  if (sinTags.length) avisos.push("Sin sus tags en telemetria.tags (o inactivos): " + sinTags.join(", ") + ".");
  if (d.factor !== 1) avisos.push(`Con factor de ajuste ${f2.format(d.factor)} (cuadre contra el recibo).`);
  $("gas-aviso").hidden = !avisos.length; $("gas-aviso").textContent = avisos.join(" ");
  $("gas-aviso").className = "gas-aviso" + (d.calculo?.ultimoError || sinTags.length ? " mal" : "");
  $("gas-sub").textContent = `Flujo calculado con la señal de cada válvula y la curva de la válvula mariposa · ${d.quemadores.length} quemadores`
    + (new Set(d.quemadores.map((q) => q.flujoMaxCfh)).size === 1 ? ` de ${f0.format(d.quemadores[0].flujoMaxCfh)} CFH a fuego alto` : "") + " · gas principal cerrado = 0";

  pintarAhora(d);
  pintarPeriodo();
}

function pintarAhora(d) {
  const T = $("gas-tiles"); T.replaceChildren();
  const tile = (lab, valor, sub) => { const t = el("div", "tile"); t.append(el("span", "t-label", lab), el("span", "t-valor", valor), el("span", "t-sub", sub)); T.append(t); };
  const hoy = hoyDe(d), qs = d.quemadores;
  const rq = hoy ? sumar([hoy.q], qs.length) : [], t = total(rq), costoHoy = costoDe(t);
  const porHorno = d.hornos.map((h) => ({ ...h, t: total(rq.filter((_, i) => qs[i].horno === h.clave)) }));
  tile("Flujo ahora", m3h(d.total.m3h), `${f0.format(d.total.cfh)} CFH · ${d.total.conGas} de ${d.total.quemadores} con gas` + (d.total.sinDato ? ` · ${d.total.sinDato} sin dato` : ""));
  tile("Costo por hora ahora", ok(d.total.costoHora) ? pesos(d.total.costoHora) + " /h" : "–",
       ok(d.precioHoy) ? `al precio vigente de ${pesos2(d.precioHoy)} por m³` : "sin precio capturado (abajo)");
  tile("Consumo hoy", m3(t.m3), hoy ? `${f0.format(t.m3 / 0.028316846592)} ft³ · de 07:00 a ${hhmm(hoy.medidoHasta)}` : "");
  tile("Costo hoy", pesos(costoHoy), porHorno.map((h) => `${h.nombre.toLowerCase()} ${pesos(costoDe(h.t))}`).join(" · "));
  const gpp = hoy && hoy.piezas > 0 && ok(costoHoy) && !t.sinPrecio ? costoHoy / hoy.piezas : null;
  tile("Gas por pieza hoy", pesos2(gpp), hoy ? `${hoy.piezas > 0 ? f2.format(t.m3 / hoy.piezas) : "–"} m³ por pieza · ${f0.format(hoy.piezas)} piezas descargadas` : "");

  const A = $("gas-ahora"); A.replaceChildren();
  d.hornos.forEach((h, hi) => {
    A.append(el("h3", "gas-horno", h.nombre));
    const g = el("div", "gas-grid"), color = colorHorno(h.clave, hi);
    qs.forEach((q, i) => {
      if (q.horno !== h.clave) return;
      const a = d.actual[i] || { estado: "sin" }, r = rq[i];
      const c = el("div", "gas-q e-" + a.estado);
      const cab = el("div", "gas-q-cab"); cab.append(el("b", null, `Quemador ${q.numero}`),
        el("span", null, a.estado === "gas" ? "● Con gas" : a.estado === "cerrado" ? "○ Gas cerrado" : "– Sin dato"));
      const fila = el("div", "fila"); fila.append(el("span", "lab", "Flujo"), el("span", "val", a.estado === "sin" ? "–" : m3h(a.m3h)));
      const barra = el("div", "gas-barra"), b = el("i"); barra.append(b);
      b.style.background = color; b.style.width = a.estado === "gas" ? Math.min(100, (100 * a.cfh) / (q.flujoMaxCfh * d.factor)) + "%" : "0";
      const det = !a.tieneTags ? "faltan sus tags en telemetria.tags"
        : a.estado === "gas" ? `válvula ${pct(a.senalPct)} → flujo ${pct(a.flujoPct)} · ${f0.format(a.cfh)} CFH`
        : a.estado === "cerrado" ? `gas principal cerrado${a.gasEn ? " (lectura de las " + hhmm(a.gasEn) + ")" : ""}`
        : a.gasEn == null ? "sin lectura vigente del gas principal" : "con gas pero sin lectura vigente de la válvula";
      c.append(cab, fila, barra, el("span", "det", det),
               el("span", "hoy", r ? `Hoy: ${m3(r.m3)} · ${pesos(r.sinPrecio ? null : r.costo)}` + (r.sin ? ` · ${horas(r.sin)} sin dato` : "") : "Hoy: –"));
      c.title = `${q.nombre} · flujo máximo ${f0.format(q.flujoMaxCfh)} CFH` + (a.senalEn ? ` · válvula leída a las ${hhmm(a.senalEn)}` : "");
      g.append(c);
    });
    A.append(g);
  });
}

// ---------- pintar: periodo (hoy / turno / rango)
function pintarPeriodo() {
  const d = modo === "rango" && gasRango ? gasRango : gas;
  if (!d) return;
  const qs = d.quemadores, hoy = hoyDe(gas);
  let lista = [], titulo = "", piezas = 0, conDatos = false;
  if (modo === "rango" && gasRango) {
    const dias = gasRango.dias || [];
    lista = dias.map((x) => x.q); piezas = dias.reduce((s, x) => s + (x.conDatos ? x.piezas : 0), 0); conDatos = dias.some((x) => x.conDatos);
    titulo = dias.length ? `Del ${diaCorto(dias[0].dia)} al ${diaCorto(dias[dias.length - 1].dia)} (${dias.length} día${dias.length === 1 ? "" : "s"})` : "Sin días";
  } else if (hoy && modo === "turno") {
    const lim = [[1, hoy.ini, hoy.t2], [2, hoy.t2, hoy.t3], [3, hoy.t3, hoy.fin]];
    const [n, a, b] = lim.find(([, a, b]) => gas.ahora >= a && gas.ahora < b) || lim[0];
    const t = hoy.turnos.find((x) => x.n === n);
    lista = [t.q]; piezas = t.piezas; conDatos = t.conDatos;
    titulo = `Turno ${n} (${TURNOS[n]}) · ${diaCorto(hoy.dia)}, de ${hhmm(a)} a ${hhmm(Math.min(hoy.medidoHasta, b))}`;
  } else if (hoy) {
    lista = [hoy.q]; piezas = hoy.piezas; conDatos = hoy.conDatos;
    titulo = `Hoy, ${diaCorto(hoy.dia)}, de 07:00 a ${hhmm(hoy.medidoHasta)}`;
  }
  const r = sumar(lista, qs.length), t = total(r), c = costoDe(t);
  const pzTxt = !conDatos ? "sin datos de gas" : piezas > 0 ? `${f0.format(piezas)} piezas descargadas · gas por pieza ${t.sinPrecio ? "–" : pesos2(c / piezas)} · ${f2.format(t.m3 / piezas)} m³ por pieza` : "sin piezas descargadas";
  $("gas-res-nota").textContent = `${titulo} · ${pzTxt} · solo cuenta el tiempo con el gas principal abierto`;
  $("gas-periodo").textContent = modo === "rango" ? "Días de producción de 07:00 a 07:00 (máximo 31)" : `Día de producción ${diaCorto(gas.hoy)}, de 07:00 a 07:00 · en curso`;
  ["gas-desde", "gas-hasta", "gas-ver"].forEach((id) => ($(id).disabled = modo !== "rango"));
  if (!rango && gas.dias?.length) { $("gas-desde").value = gas.dias[0].dia; $("gas-hasta").value = gas.hoy; }
  $("gas-desde").max = $("gas-hasta").max = gas.hoy;

  const T = $("gas-tabla"); T.replaceChildren();
  const th = el("thead"), tr = el("tr");
  ["Quemador", "Con gas", "Flujo promedio", "Consumo", "% del total", "Costo", "Sin dato"].forEach((x, i) => tr.append(el("th", i ? "num" : null, x)));
  th.append(tr);
  const tb = el("tbody");
  const fila = (nombre, x, color, cl) => {
    const f = el("tr", cl);
    const td = (v) => f.append(el("td", "num", v));
    f.append(el("td", null, nombre));
    td(horas(x.gas)); td(x.gas > 0 ? m3h(x.m3 / (x.gas / 3600)) : "–"); td(m3(x.m3));
    const cp = el("td", "num"), w = el("span", "gas-pct"), barra = el("i"), b = el("b");
    const p = t.m3 > 0 ? (100 * x.m3) / t.m3 : 0;
    b.style.width = p + "%"; b.style.background = color; barra.append(b); w.append(barra, pct(t.m3 > 0 ? p : null)); cp.append(w); f.append(cp);
    td(pesos(x.sinPrecio && !x.costo ? null : x.costo)); td(x.sin > 0 ? horas(x.sin) : "–");
    return f;
  };
  qs.forEach((q, i) => tb.append(fila(q.nombre, r[i], colorHorno(q.horno, d.hornos.findIndex((h) => h.clave === q.horno)))));
  const tf = el("tfoot"); tf.append(fila("Todos", { ...t, costo: c ?? 0, sinPrecio: c == null ? t.sinPrecio : 0 }, css("--texto-3")));
  T.append(th, tb, tf);
}

// ---------- gráfica de flujo
function pintarSerie() {
  if (!serie) return;
  const s = serie, pts = s.puntos || [];
  $("gas-graf-sub").textContent = `m³/h · cada punto = promedio de ${s.seg >= 3600 ? "1 h" : s.seg / 60 + " min"} · hornos apilados · pasa el mouse para ver hora, m³/h y $/h`;
  if (graf) { graf.destroy(); graf = null; }
  if (!pts.length) return;
  const t2 = css("--texto-2"), rej = css("--rejilla"), precio = gas?.precioHoy;
  const ds = s.hornos.map((h, i) => {
    const c = colorHorno(h.clave, i);
    return { label: h.nombre, data: pts.map((p) => ({ x: p[0], y: p[1 + i] })), borderColor: c, backgroundColor: rgba(c, 0.55),
             borderWidth: 1.5, pointRadius: 0, pointHoverRadius: 3, fill: i ? "-1" : "origin", spanGaps: false, stepped: "after" };
  });
  const fecha = (ms) => new Date(ms).toLocaleString(LOC, { weekday: "short", day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false });
  graf = new Chart($("gas-graf"), {
    type: "line", data: { datasets: ds },          // apiladas: el primero llena desde 0 y el siguiente hasta el de abajo ("-1")
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, parsing: false, normalized: true,
      interaction: { mode: "index", intersect: false },
      scales: {
        x: { type: "linear", min: s.ini, max: pts[pts.length - 1][0] + s.seg * 1000, grid: { display: false }, border: { color: rej },
             afterBuildTicks: (ax) => {
               const paso = (s.horas === 8 ? 1 : s.horas === 24 ? 3 : 24) * 3600e3, t = [], f = new Date(ax.min);
               f.setMinutes(0, 0, 0); if (s.horas > 24) f.setHours(0);
               for (let v = f.getTime(); v <= ax.max; v += paso) if (v >= ax.min) t.push({ value: v });
               ax.ticks = t; },
             ticks: { color: t2, autoSkip: false, maxRotation: 0,
                      callback: (v) => (s.horas > 24 ? new Date(v).toLocaleDateString(LOC, { weekday: "short", day: "2-digit" }) : hhmm(v)) } },
        y: { stacked: true, min: 0, grid: { color: rej }, border: { display: false }, title: { display: true, text: "m³/h", color: t2 },
             ticks: { color: t2, callback: (v) => f0.format(v) } },
      },
      plugins: {
        legend: { position: "top", align: "end", reverse: true, labels: { color: t2, boxWidth: 12, boxHeight: 12 } },
        tooltip: { backgroundColor: css("--superficie"), titleColor: css("--texto"), bodyColor: t2, borderColor: rej, borderWidth: 1, padding: 10,
          itemSort: (a, b) => b.datasetIndex - a.datasetIndex,
          callbacks: {
            title: (it) => fecha(it[0].parsed.x),
            label: (c) => ` ${c.dataset.label}: ${c.parsed.y == null ? "sin dato" : m3h(c.parsed.y)}`,
            footer: (it) => {
              const p = pts[it[0].dataIndex], tot = s.hornos.reduce((a, _, i) => a + (p[1 + i] || 0), 0);
              if (s.hornos.every((_, i) => p[1 + i] == null)) return "";
              return `Total: ${m3h(tot)}` + (ok(precio) ? ` · ${pesos(tot * precio)}/h` : "") + (p[1 + s.hornos.length] > 0 ? ` · ${horas(p[1 + s.hornos.length])}-quemador sin dato` : "");
            } } },
      },
    },
  });
}

// ---------- histórico
const corto = (f) => (agrupar === "dia" ? f.nombre.slice(0, 9) : agrupar === "semana" ? f.nombre.split(" · ")[0] : agrupar === "mes" ? f.nombre.slice(0, 3) + " " + f.nombre.slice(-2) : f.nombre);
function pintarHist() {
  if (!hist) return;
  const h = hist, filas = h.filas, T = h.total;
  const nombreA = { dia: "día", semana: "semana", mes: "mes", anio: "año" }[agrupar];
  document.querySelectorAll("#gh-agrupar button").forEach((b) => b.setAttribute("aria-pressed", String(b.dataset.a === agrupar)));
  $("gh-nota").textContent = { dia: "Días de producción (máximo 1,100)", semana: "Semanas de lunes a domingo", mes: "Meses de calendario", anio: "Años" }[agrupar];
  // tarjetas
  const X = $("gh-tiles"); X.replaceChildren();
  const tile = (lab, valor, sub) => { const t = el("div", "tile"); t.append(el("span", "t-label", lab), el("span", "t-valor", valor), el("span", "t-sub", sub)); X.append(t); };
  const completos = filas.filter((f) => !f.enCurso && !f.parcial && f.diasConDatos === f.dias && f.m3 > 0);
  const prom = (k) => (completos.length ? completos.reduce((s, f) => s + (f[k] || 0), 0) / completos.length : null);
  tile("Consumo del rango", T.diasConDatos ? m3(T.m3) : "–", h.hornos.map((x, i) => `${x.nombre.toLowerCase()} ${m3(T.porHorno[i])}`).join(" · "));
  tile("Costo del rango", pesos(T.costo), ok(T.precioProm) ? `precio promedio ${pesos2(T.precioProm)} por m³` + (T.m3SinPrecio > 0 ? ` · ${m3(T.m3SinPrecio)} sin precio` : "") : "sin precio capturado");
  tile(`Promedio por ${nombreA} completo`, m3(prom("m3")), completos.length ? `${pesos(prom("costo"))} por ${nombreA} · ${completos.length} ${nombreA === "mes" ? "meses" : nombreA + "s"}` : `todavía no hay un ${nombreA} completo con datos`);
  tile("Gas por pieza", pesos2(T.gasPorPieza), `${ok(T.m3PorPieza) ? f2.format(T.m3PorPieza) : "–"} m³ por pieza · ${f0.format(T.piezasConDatos)} piezas`);

  // gráfica de barras
  const ley = $("gh-ley"); ley.replaceChildren();
  h.hornos.forEach((x, i) => { const s = el("span"), c = el("i"); c.style.background = colorHorno(x.clave, i); s.append(c, x.nombre); ley.append(s); });
  $("gh-graf-tit").textContent = `Consumo por ${nombreA}`;
  if (histGraf) { histGraf.destroy(); histGraf = null; }
  const t2 = css("--texto-2"), rej = css("--rejilla");
  histGraf = new Chart($("gh-graf"), {
    type: "bar",
    data: { labels: filas.map(corto),
            datasets: h.hornos.map((x, i) => { const c = colorHorno(x.clave, i);
              return { label: x.nombre, data: filas.map((f) => (f.diasConDatos ? f.porHorno[i] : null)), backgroundColor: filas.map((f) => rgba(c, f.enCurso || f.parcial ? 0.45 : 0.9)),
                       borderRadius: 2, maxBarThickness: 70 }; }).reverse() },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false,
      interaction: { mode: "index", intersect: false },
      scales: { x: { stacked: true, grid: { display: false }, ticks: { color: t2, maxRotation: 0, autoSkip: true } },
                y: { stacked: true, beginAtZero: true, grid: { color: rej }, border: { display: false }, title: { display: true, text: "m³", color: t2 },
                     ticks: { color: t2, callback: (v) => f0.format(v) } } },
      plugins: {
        legend: { display: false },
        tooltip: { backgroundColor: css("--superficie"), titleColor: css("--texto"), bodyColor: t2, borderColor: rej, borderWidth: 1, padding: 10,
          itemSort: (a, b) => b.datasetIndex - a.datasetIndex,
          callbacks: {
            title: (it) => { const f = filas[it[0].dataIndex]; return f.nombre + (f.enCurso ? " (en curso)" : f.parcial ? " (incompleto en el rango)" : ""); },
            label: (c) => ` ${c.dataset.label}: ${m3(c.parsed.y)}`,
            footer: (it) => { const f = filas[it[0].dataIndex];
              return f.diasConDatos ? [`Total: ${m3(f.m3)} · ${pesos(f.costo)}`, `${f0.format(f.piezasConDatos)} piezas · ${pesos2(f.gasPorPieza)} por pieza`] : "sin datos de gas"; } } },
      },
    },
  });

  // tabla (lo más reciente arriba)
  const Tb = $("gh-tabla"); Tb.replaceChildren();
  $("gh-tabla-tit").textContent = { dia: "Por día de producción", semana: "Por semana", mes: "Por mes", anio: "Por año" }[agrupar];
  const cols = [{ dia: "Día", semana: "Semana", mes: "Mes", anio: "Año" }[agrupar], "Consumo", ...h.hornos.map((x) => x.nombre), "Costo", "Precio prom.", "Piezas", "Gas por pieza", "m³ por pieza", "Sin dato"];
  const th = el("thead"), tr = el("tr"); cols.forEach((x, i) => tr.append(el("th", i ? "num" : null, x))); th.append(tr);
  const tb = el("tbody");
  const fila = (f, padre, nombre) => {
    const r = el("tr", f.diasConDatos ? null : "gas-sin");
    const td = (v) => r.append(el("td", "num", v));
    r.append(el("td", null, nombre + (f.enCurso ? " (en curso)" : f.parcial ? " (incompleto)" : "")));
    if (!f.diasConDatos) { const c = el("td", "num", "sin datos de gas"); c.colSpan = cols.length - 1; c.style.textAlign = "left"; r.append(c); padre.append(r); return; }
    td(m3(f.m3)); f.porHorno.forEach((v) => td(m3(v)));
    td(pesos(f.costo) + (f.m3SinPrecio > 0 && ok(f.costo) ? " *" : "")); td(pesos2(f.precioProm)); td(f0.format(f.piezas));
    const gp = el("td", "num"); gp.append(el("b", null, pesos2(f.gasPorPieza))); r.append(gp);
    td(ok(f.m3PorPieza) ? f2.format(f.m3PorPieza) : "–"); td(f.horasSinDato > 0 ? horas(f.horasSinDato * 3600) : "–");
    if (f.diasConDatos < f.dias) r.title = `${f.dias - f.diasConDatos} de ${f.dias} días sin datos de gas`;
    padre.append(r);
  };
  [...filas].reverse().forEach((f) => fila(f, tb, f.nombre));
  const tf = el("tfoot"); fila(T, tf, "Total");
  Tb.append(th, tb, tf);
  if (filas.some((f) => f.m3SinPrecio > 0 && ok(f.costo))) {
    const p = el("tr"), c = el("td", "nota", "* parte del consumo no tiene precio capturado: el costo es solo de los días con precio."); c.colSpan = cols.length; p.append(c); tf.append(p);
  }
  ligasDescarga();
}
function ligasDescarga() {
  if (!hist) return;
  const q = `agrupar=${agrupar}&desde=${hist.desde}&hasta=${hist.hasta}&detalle=${$("gh-detalle").value}`;
  $("gh-xlsx").href = `/api/excel/gas?${q}&formato=xlsx`;
  $("gh-csv").href = `/api/excel/gas?${q}&formato=csv`;
}

// ---------- precio y factor
function pintarPrecios() {
  if (!precios) return;
  document.querySelectorAll(".gp-clave").forEach((x) => (x.hidden = !config.requiereClave));
  const T = $("gp-tabla"); T.replaceChildren();
  const th = el("thead"), tr = el("tr");
  ["Vigente desde", "Precio por m³", "Nota", "Capturado", ""].forEach((x, i) => tr.append(el("th", i === 1 ? "num" : null, x))); th.append(tr);
  const tb = el("tbody");
  if (!precios.precios.length) { const r = el("tr"), c = el("td", "vacio", "Todavía no hay precios capturados."); c.colSpan = 5; r.append(c); tb.append(r); }
  for (const p of precios.precios) {
    const r = el("tr", p.anulado ? "gas-anulado" : null);
    r.append(el("td", null, diaCorto(p.desde) + "/" + p.desde.slice(0, 4)), el("td", "num", pesos2(p.precio)), el("td", null, p.nota || ""),
             el("td", null, `${p.capturado} · ${p.desdeEquipo === "127.0.0.1" ? "esta compu" : p.desdeEquipo}`));
    const c = el("td");
    if (p.anulado) c.append(el("span", "nota", "Anulado: " + (p.motivo || "")));
    else {
      const b = el("button", "btn-sec", "Anular"); b.type = "button";
      b.onclick = async () => {
        const motivo = prompt(`Motivo para anular el precio de ${pesos2(p.precio)} desde ${p.desde}:`);
        if (!motivo) return;
        try { precios = await enviar("/api/gas/precio/anular", { id: p.id, motivo, clave: $("gp-clave").value }); mensaje("gp-msg", "Precio anulado."); recargarTodo(); }
        catch (e) { mensaje("gp-msg", e.message, true); }
      };
      c.append(b);
    }
    r.append(c); tb.append(r);
  }
  T.append(th, tb);
  $("gf-actual").textContent = f2.format(precios.factor) + (precios.factorCambiadoEl ? ` (desde ${precios.factorCambiadoEl}${precios.factorNota ? " · " + precios.factorNota : ""})` : "");
  if (!$("gp-desde").value) $("gp-desde").value = iso(new Date()).slice(0, 8) + "01";
}
const mensaje = (id, t, mal) => { $(id).textContent = t; $(id).className = "nota gas-msg" + (mal ? " error-texto" : ""); };
const numero = (s) => { const v = parseFloat(String(s).replace(/[$,\s]/g, "")); return isFinite(v) ? v : null; };

$("gp-form").onsubmit = async (e) => {
  e.preventDefault();
  const precio = numero($("gp-precio").value);
  if (!$("gp-desde").value || !precio) { mensaje("gp-msg", "Escribe la fecha y el precio por m³.", true); return; }
  try {
    precios = await enviar("/api/gas/precio", { desde: $("gp-desde").value, precio, nota: $("gp-nota").value, clave: $("gp-clave").value });
    mensaje("gp-msg", `Guardado: ${pesos2(precio)} por m³ desde el ${$("gp-desde").value}.`);
    $("gp-precio").value = ""; $("gp-nota").value = ""; recargarTodo();
  } catch (err) { mensaje("gp-msg", err.message, true); }
};
$("gf-calc").onclick = async () => {
  const a = $("gf-desde").value, b = $("gf-hasta").value, rec = numero($("gf-m3").value);
  if (!a || !b || !rec) { mensaje("gf-msg", "Escribe el periodo del recibo y los m³ facturados.", true); return; }
  try {
    const h = await pedir(`/api/gas/historico?agrupar=anio&desde=${a <= b ? a : b}&hasta=${a <= b ? b : a}`);
    const sinFactor = h.total.m3 / h.factor;
    $("gf-calculado").textContent = m3(sinFactor) + (h.total.diasConDatos < h.total.dias ? ` (${h.total.dias - h.total.diasConDatos} días sin datos)` : "");
    if (sinFactor > 0) { const s = rec / sinFactor; $("gf-sugerido").textContent = f2.format(s); $("gf-factor").value = s.toFixed(4); mensaje("gf-msg", ""); }
    else { $("gf-sugerido").textContent = "–"; mensaje("gf-msg", "No hay consumo calculado en ese periodo.", true); }
  } catch (e) { mensaje("gf-msg", e.message, true); }
};
async function fijarFactor(factor) {
  const a = $("gf-desde").value, b = $("gf-hasta").value, rec = numero($("gf-m3").value);
  const nota = factor === 1 ? "Sin ajuste" : a && b && rec ? `Recibo del ${a} al ${b}: ${f0.format(rec)} m³` : "";
  try { precios = await enviar("/api/gas/factor", { factor, nota, clave: $("gf-clave").value }); mensaje("gf-msg", `Factor ${f2.format(factor)} aplicado.`); recargarTodo(); }
  catch (e) { mensaje("gf-msg", e.message, true); }
}
$("gf-fijar").onsubmit = (e) => { e.preventDefault(); const f = numero($("gf-factor").value); if (!f) { mensaje("gf-msg", "Escribe el factor.", true); return; } fijarFactor(f); };
$("gf-quitar").onclick = () => fijarFactor(1);

// ---------- controles
document.querySelectorAll("[data-gmodo]").forEach((b) => (b.onclick = () => {
  modo = b.dataset.gmodo;
  document.querySelectorAll("[data-gmodo]").forEach((x) => x.setAttribute("aria-pressed", String(x === b)));
  if (modo === "rango") $("gas-ver").onclick(); else pintarPeriodo();
}));
$("gas-ver").onclick = async () => {
  const a = $("gas-desde").value, b = $("gas-hasta").value;
  if (!a || !b) return;
  rango = a <= b ? { desde: a, hasta: b } : { desde: b, hasta: a };
  try { gasRango = await pedir(`/api/gas?desde=${rango.desde}&hasta=${rango.hasta}`); $("gas-error").hidden = true; pintarPeriodo(); }
  catch (e) { $("gas-error").hidden = false; $("gas-error").textContent = e.message; }
};
document.querySelectorAll("#gas-rangos button").forEach((b) => (b.onclick = () => { horasSel = +b.dataset.h; cargarSerie(); }));
document.querySelectorAll("#gh-agrupar button").forEach((b) => (b.onclick = () => {
  agrupar = b.dataset.a; $("gh-desde").value = ""; $("gh-hasta").value = ""; cargarHist();     // cada agrupado con su rango por omisión
}));
$("gh-ver").onclick = () => cargarHist();
$("gh-detalle").onchange = ligasDescarga;
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { if (visible()) { pintar(); pintarSerie(); pintarHist(); } });

// ---------- abrir (lo llama hornos.js)
window.mostrarGas = () => {
  if (!gas || Date.now() - ultimaCarga > 20_000) cargar(); else pintar();
  if (!serie) cargarSerie(); else pintarSerie();
  if (!hist) cargarHist(); else pintarHist();
  if (!precios) cargarPrecios();
  if (!iniciado) {
    iniciado = true;
    setInterval(() => {                         // cada 60 s mientras se ve (los datos llegan por lotes cada 10 min)
      if (document.hidden || !visible()) return;
      cargar(); cargarSerie();
      if (Date.now() - ultimaHist > 300_000 && hist && hist.hasta >= hist.hoy) cargarHist();
    }, 60_000);
  }
};
})();
