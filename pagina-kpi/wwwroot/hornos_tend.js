/* Mantenimiento > GAT > Tendencias: SALUD DE LOS QUEMADORES, por quemador y día de producción.
   Pide /api/hornos/<clave>/salud?desde=&hasta= y aquí calcula la tendencia de cada medida con la MISMA recta y la
   misma regla de Tendencias (window.TendCalc: señal ÷ ruido de 2 o más = real, ~95 %, con 7 días o más).
   Va en su propio bloque (usa $, pedir, config, puede, css, rgba, esNum de app.js). */
(() => {
"use strict";

const LOC = "es-MX", nfs = {};
const num = (v, d = 1) => (esNum(v) && isFinite(v) ? (nfs[d] ??= new Intl.NumberFormat(LOC, { minimumFractionDigits: d, maximumFractionDigits: d })).format(v) : "–");
const sg = (v, d = 1) => (esNum(v) ? (v > 0 ? "+" : v < 0 ? "−" : "±") + num(Math.abs(v), d) : "–");
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const DIAS = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];
const aFecha = (s) => { const [y, m, d] = s.slice(0, 10).split("-").map(Number); return new Date(y, m - 1, d); };
const isoF = (f) => `${f.getFullYear()}-${String(f.getMonth() + 1).padStart(2, "0")}-${String(f.getDate()).padStart(2, "0")}`;
const diaCorto = (s) => { const f = aFecha(s); return `${DIAS[f.getDay()]} ${String(f.getDate()).padStart(2, "0")}/${String(f.getMonth() + 1).padStart(2, "0")}`; };
const leer = (k) => { try { return localStorage.getItem("hs." + k); } catch { return null; } };
const guardar = (k, v) => { try { localStorage.setItem("hs." + k, v); } catch { /* sin almacenamiento */ } };

const MIN_REGIMEN = 30, MIN_ACTIVO = 30;        // un día cuenta si tuvo 30 min o más en régimen / activo
const ALERTA = 3;                               // encendidos cortos o bajadas en el periodo que ya se marcan en rojo
const st = { u: null, maqs: [], maq: null, dias: [15, 30, 60, 90].includes(+leer("dias")) ? +leer("dias") : 30, datos: {}, sel: null, cargando: false,
             vista: leer("vista") === "arr" ? "arr" : "salud", arr: {}, aSel: null };
const graf = {};
const destruir = (k) => { if (graf[k]) { graf[k].destroy(); delete graf[k]; } };

function periodo() {
  const f = new Date(); f.setHours(f.getHours() - 7);        // día de producción de hoy (07:00 a 07:00)
  const hasta = isoF(f); f.setDate(f.getDate() - (st.dias - 1));
  return { desde: isoF(f), hasta };
}
const T = () => window.TendCalc;
const tend = (pts) => (T() ? T().tendencia(pts) : { estado: "pocos", n: pts.length });
const real = (tr) => tr.estado === "alza" || tr.estado === "baja";
/** Promedio (ponderado por minutos) de los últimos 7 días con datos. */
const ultimos = (l, campo, peso) => { const xs = l.filter((r) => esNum(campo(r)) && peso(r) > 0).slice(-7); const w = xs.reduce((s, r) => s + peso(r), 0); return w ? xs.reduce((s, r) => s + campo(r) * peso(r), 0) / w : null; };

/** Todo lo de un quemador en el periodo. */
function analizarQ(dias, M) {
  const val = dias.filter((r) => r.minRegimen >= MIN_REGIMEN && esNum(r.valvula));
  const trV = tend(val.map((r) => ({ dia: r.dia, v: r.valvula })));
  const llamas = (M.llamas || []).map((s) => {
    const ds = dias.filter((r) => r.minActivo >= MIN_ACTIVO && esNum(r.llama?.[s.clave]));
    return { s, dias: ds, tr: tend(ds.map((r) => ({ dia: r.dia, v: r.llama[s.clave] }))), ult: ultimos(ds, (r) => r.llama[s.clave], (r) => r.minActivo) };
  });
  const conAct = dias.filter((r) => r.horasAct > 0);
  return {
    dias, val, trV, valUlt: ultimos(val, (r) => r.valvula, (r) => r.minRegimen), llamas,
    encDia: conAct.length ? conAct.reduce((s, r) => s + r.enc, 0) / conAct.length : null,
    cortos: dias.reduce((s, r) => s + r.cortos, 0), bajadas: dias.reduce((s, r) => s + r.bajadas, 0),
    horas: dias.reduce((s, r) => s + r.horasAct, 0), sp: ultimos(val, (r) => r.sp, (r) => r.minRegimen),
    valSube: real(trV) && trV.m > 0, llamaBaja: llamas.filter((x) => real(x.tr) && x.tr.m < 0),
  };
}
const chip = (tr, malo) => {
  if (!tr || tr.estado === "pocos") return `<span class="z z-sin">Pocos días</span>`;
  if (tr.estado === "plana") return `<span class="z z-sin">● Estable</span>`;
  const sube = tr.estado === "alza", mal = (malo === "sube") === sube;
  return `<span class="z ${mal ? "z-peligro" : "z-sin"}">${sube ? "▲ Sube" : "▼ Baja"}</span>`;
};
const ptsDia = (tr) => (tr?.ajuste && real(tr) ? `${sg(tr.m, 2)} puntos por día` : "");

// ---------- cargar
async function cargar() {
  if (!st.maq) return;
  document.querySelectorAll("#hs-vista button").forEach((b) => b.setAttribute("aria-pressed", String(b.dataset.v === st.vista)));
  $("hs-salud").hidden = st.vista !== "salud"; $("ha").hidden = st.vista !== "arr";
  const grupo = st.maqs[0]?.grupo || st.maqs[0]?.nombre || "";
  $("hs-titulo").firstChild.textContent = (st.vista === "arr" ? "Arranques de los hornos · " : "Tendencias de los quemadores · ") + grupo + " ";
  const ay = $("hs-titulo").querySelector(".ayuda"); if (ay) ay.dataset.man = st.vista === "arr" ? "arranques" : "quemadores";
  $("hs-titulo").nextElementSibling.textContent = st.vista === "arr"
    ? "Cuánto tarda cada horno en llegar a su set point después de arrancar en frío, y si cada vez calienta más lento. Misma prueba de tendencia de Tendencias."
    : "Por día, solo con el quemador activo: cuánto tiene que abrir la válvula para sostener la temperatura, qué tan fuerte es la llama y cómo encienden. «Sube» / «Baja» = tendencia real (~95 %), con la misma prueba de Tendencias.";
  if (st.vista === "arr") return cargarArr();
  const { desde, hasta } = periodo(), k = `${st.maq}|${desde}|${hasta}`;
  marcar();
  if (st.datos[k] && Date.now() - st.datos[k]._t < 300_000) { pintar(st.datos[k]); return; }
  st.cargando = true;
  $("hs-estado").textContent = "Calculando… (la primera vez lee los datos de cada minuto de los quemadores y puede tardar un poco)";
  try {
    const d = await pedir(`/api/hornos/${st.maq}/salud?desde=${desde}&hasta=${hasta}`);
    d._t = Date.now(); st.datos[k] = d; $("hs-error").hidden = true;
    if (`${st.maq}|${periodo().desde}|${periodo().hasta}` === k) pintar(d);
  } catch (e) {
    $("hs-error").hidden = false; $("hs-error").textContent = "No se pudo calcular la salud de los quemadores: " + e.message; $("hs-estado").textContent = "";
  } finally { st.cargando = false; }
}
function marcar() {
  $("hs-maq").replaceChildren(...st.maqs.map((m) => { const b = document.createElement("button"); b.type = "button"; b.className = "btn-sec" + (m.clave === st.maq ? " on" : "");
    b.textContent = m.pestana || m.nombre; b.onclick = () => { if (st.maq !== m.clave) { st.maq = m.clave; st.sel = null; guardar("maq", m.clave); cargar(); } }; return b; }));
  document.querySelectorAll("#hs-dias button").forEach((b) => b.classList.toggle("on", +b.dataset.dias === st.dias));
}

// ---------- pintar
function pintar(d) {
  const M = d.maquina, porQ = {};
  for (const r of d.dias) (porQ[r.q] ??= []).push(r);
  const Q = M.nombres.map((nombre, i) => ({ q: i + 1, nombre, zona: i < M.zonas ? i + 1 : null, a: analizarQ(porQ[i + 1] || [], M) }));
  st.Q = Q; st.M = M; st.cfg = d.config;
  $("hs-estado").textContent = `${diaCorto(d.desde)} a ${diaCorto(d.hasta)} · ${M.nombre}`;
  // aviso: qué conviene revisar y si es de un quemador o de todos
  const conQ = Q.filter((x) => x.a.dias.length);
  const vs = conQ.filter((x) => x.a.valSube), lb = conQ.filter((x) => x.a.llamaBaja.length), ev = conQ.filter((x) => x.a.cortos >= ALERTA || x.a.bajadas >= ALERTA);
  const partes = [];
  if (vs.length && vs.length >= Math.max(2, conQ.length / 2)) partes.push(`<b>Sube la válvula de ${vs.length} de ${conQ.length} quemadores a la vez:</b> puede ser algo común (más carga, clima, presión de gas de la planta, extracción), no un quemador`);
  else if (vs.length) partes.push(`<b>Válvula que sube:</b> ${vs.map((x) => esc(x.nombre)).join(", ")}`);
  if (lb.length) partes.push(`<b>Llama que baja:</b> ${lb.map((x) => `${esc(x.nombre)} (${x.a.llamaBaja.map((l) => esc(l.s.nombre)).join(", ")})`).join(", ")}`);
  if (ev.length) partes.push(`<b>Encendidos cortos o bajadas de llama que se repiten:</b> ${ev.map((x) => esc(x.nombre)).join(", ")}`);
  const av = $("hs-aviso");
  av.className = "hs-aviso" + (partes.length ? " mal" : "");
  av.innerHTML = partes.length ? partes.join(" · ") : (conQ.length ? "Ningún quemador muestra cambios de cuidado en el periodo." : "No hay días con quemadores activos en el periodo.");
  // tabla
  const ll = M.llamas || [];
  $("hs-th").innerHTML = `<tr><th>Quemador</th><th class="num">Válvula para sostener<span class="pv-sub">% en régimen · últimos 7 días</span></th><th>Tendencia de la válvula</th>
    ${ll.map((s) => `<th class="num">${esc(s.nombre)}<span class="pv-sub">% activo · 7 días</span></th>`).join("")}<th>Tendencia de la llama</th>
    <th class="num">Encendidos<span class="pv-sub">por día</span></th><th class="num">Encendidos cortos<span class="pv-sub">menos de ${num(d.config.minCorto, 0)} min · en el periodo</span></th>
    <th class="num">Bajadas de llama<span class="pv-sub">activo y llama &lt; ${num(d.config.llamaBaja, 0)} %</span></th></tr>`;
  $("hs-tb").innerHTML = Q.map(({ q, nombre, zona, a }) => {
    if (!a.dias.length) return `<tr data-q="${q}"><td><b>${esc(nombre)}</b>${zona ? `<span class="pv-sub">zona ${zona}</span>` : ""}</td><td colspan="${5 + ll.length}" class="nota">Sin días con el quemador activo en el periodo.</td></tr>`;
    const peor = a.llamas.filter((x) => x.tr.estado !== "pocos").sort((x, y) => (x.tr.t ?? 0) - (y.tr.t ?? 0))[0];
    return `<tr data-q="${q}" class="${st.sel === q ? "sel" : ""}" tabindex="0">
      <td><b>${esc(nombre)}</b><span class="pv-sub">${zona ? "zona " + zona : "sin zona de temperatura"}</span></td>
      <td class="num">${esNum(a.valUlt) ? num(a.valUlt, 0) + " %" : "–"}<span class="pv-sub">${a.val.length} días en régimen</span></td>
      <td>${chip(a.trV, "sube")}<span class="pv-sub">${ptsDia(a.trV)}</span></td>
      ${a.llamas.map((x) => `<td class="num">${esNum(x.ult) ? num(x.ult, 0) + " %" : "–"}</td>`).join("")}
      <td>${peor ? chip(peor.tr, "baja") + `<span class="pv-sub">${real(peor.tr) ? esc(peor.s.nombre) + " · " + ptsDia(peor.tr) : ""}</span>` : `<span class="z z-sin">Pocos días</span>`}</td>
      <td class="num">${num(a.encDia, 1)}</td>
      <td class="num${a.cortos >= ALERTA ? " hs-rojo" : ""}">${a.cortos}</td>
      <td class="num${a.bajadas >= ALERTA ? " hs-rojo" : ""}">${a.bajadas}</td></tr>`;
  }).join("");
  document.querySelectorAll("#hs-tb tr[data-q]").forEach((r) => {
    r.onclick = () => escoger(+r.dataset.q, true);
    r.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); escoger(+r.dataset.q, true); } };
  });
  $("hs-ley").innerHTML = `<b>En régimen</b> = quemador activo todo el minuto, desde hace 10 min o más, y la temperatura de su zona (zona n = quemador n) a ±${num(d.config.tolerancia, 0)}${esc(d.config.unidad)} del set point. ` +
    `<b>Encendido corto</b> = pasó a activo y se apagó en menos de ${num(d.config.minCorto, 0)} min: posible disparo por falla de llama. <b>Bajada de llama</b> = estando activo, una llama (no el piloto) bajó de ${num(d.config.llamaBaja, 0)} %; minutos seguidos cuentan como una. ` +
    `Un día cuenta con ${MIN_REGIMEN} min o más en régimen (válvula) o activo (llama). En rojo: tendencia real en la dirección mala, o ${ALERTA} o más eventos.`;
  if (!st.sel || !Q.some((x) => x.q === st.sel && x.a.dias.length)) st.sel = (Q.find((x) => x.a.valSube || x.a.llamaBaja.length) || Q.find((x) => x.a.dias.length))?.q || null;
  pintarDetalle();
}
function escoger(q, desplazar) {
  st.sel = q;
  document.querySelectorAll("#hs-tb tr[data-q]").forEach((r) => r.classList.toggle("sel", +r.dataset.q === q));
  pintarDetalle();
  if (desplazar) $("hs-det").scrollIntoView({ behavior: "smooth", block: "nearest" });
}

// ---------- detalle de un quemador
const opc = (fy, extra = {}) => ({ responsive: true, maintainAspectRatio: false, animation: false, interaction: { mode: "index", intersect: false },
  plugins: { legend: { display: false } },
  scales: { x: { grid: { display: false }, ticks: { maxTicksLimit: 8, maxRotation: 0, color: css("--texto-2") } },
            y: { grid: { color: css("--rejilla") }, grace: "8%", ticks: { callback: fy, color: css("--texto-2") } }, ...extra } });
const ley = (items) => items.map(([c, t, g]) => `<span><i class="${g ? "guion" : "punto"}" style="${g ? "color" : "background"}:${c}"></i>${t}</span>`).join("");
function pintarDetalle() {
  ["g1", "g2", "g3"].forEach(destruir);
  const x = st.Q?.find((y) => y.q === st.sel), cont = $("hs-det");
  cont.hidden = !x || !x.a.dias.length; if (cont.hidden) return;
  const { a, nombre, zona } = x, M = st.M, cfg = st.cfg;
  $("hs-det-tit").textContent = `${nombre} · salud`;
  $("hs-det-sub").textContent = [zona ? `zona ${zona}` : "sin zona de temperatura", esNum(a.sp) ? `set point ${num(a.sp, 0)}${cfg.unidad}` : "",
    `${a.dias.length} días con el quemador activo · ${num(a.horas, 0)} h activo`].filter(Boolean).join(" · ");
  const est = $("hs-det-est");
  const malo = a.valSube || a.llamaBaja.length || a.cortos >= ALERTA || a.bajadas >= ALERTA;
  est.className = "z " + (malo ? "z-peligro" : "z-sin");
  est.textContent = a.valSube ? "▲ Válvula sube · atención" : a.llamaBaja.length ? "▼ Llama baja · atención" : malo ? "Eventos que se repiten" : "● Sin cambios de cuidado";
  // 1) válvula en régimen + set point
  const labs = a.dias.map((r) => diaCorto(r.dia)), idx = Object.fromEntries(a.dias.map((r, i) => [r.dia, i]));
  const enLabs = (pts, f) => { const out = labs.map(() => null); pts.forEach((p, i) => { if (p.dia in idx) out[idx[p.dia]] = f(p, i); }); return out; };
  const rojo = css("--mal"), gris = css("--texto-3"), t2 = css("--te-tend") || css("--texto-2");
  const colV = a.valSube ? rojo : css("--ho-c1");
  const dsV = [{ label: "Válvula en régimen", data: enLabs(a.val, (r) => r.valvula), borderColor: colV, backgroundColor: colV, pointRadius: 2.6, borderWidth: 1.6, spanGaps: true }];
  if (a.trV.ajuste) dsV.push({ label: "Tendencia", data: enLabs(a.trV.puntos, (p, i) => a.trV.ajuste[i]), borderColor: t2, borderDash: [5, 4], borderWidth: 1.4, pointRadius: 0, spanGaps: true });
  const conSp = a.val.some((r) => esNum(r.sp));
  if (conSp) dsV.push({ label: "Set point", data: enLabs(a.val, (r) => r.sp), borderColor: gris, borderWidth: 1.2, pointRadius: 0, spanGaps: true, yAxisID: "y2" });
  graf.g1 = new Chart($("hs-g1"), { type: "line", data: { labels: labs, datasets: dsV },
    options: opc((v) => num(v, 0) + " %", conSp ? { y2: { position: "right", grid: { display: false }, grace: "20%", ticks: { color: gris, callback: (v) => num(v, 0) + cfg.unidad } } } : {}) });
  $("hs-l1").innerHTML = ley([[colV, "Promedio del día en régimen"], ...(a.trV.ajuste ? [[t2, "Tendencia", true]] : []), ...(conSp ? [[gris, "Set point (eje derecho)"]] : [])]);
  // 2) llamas
  const COL = ["--ho-c3", "--ho-c2", "--ho-c1", "--ho-c4"];
  const dsL = [], lL = [];
  a.llamas.forEach((l, j) => {
    const c = css(COL[j % COL.length]);
    dsL.push({ label: l.s.nombre, data: enLabs(l.dias, (r) => r.llama[l.s.clave]), borderColor: c, backgroundColor: c, pointRadius: 2.2, borderWidth: 1.5, spanGaps: true });
    lL.push([c, l.s.nombre]);
    if (l.tr.ajuste && real(l.tr)) { dsL.push({ label: "Tendencia " + l.s.nombre, data: enLabs(l.tr.puntos, (p, i) => l.tr.ajuste[i]), borderColor: c, borderDash: [5, 4], borderWidth: 1.3, pointRadius: 0, spanGaps: true }); }
  });
  if (a.llamas.some((l) => l.tr.ajuste && real(l.tr))) lL.push([t2, "Tendencia (solo si es real)", true]);
  graf.g2 = new Chart($("hs-g2"), { type: "line", data: { labels: labs, datasets: dsL }, options: opc((v) => num(v, 0) + " %") });
  $("hs-l2").innerHTML = ley(lL);
  // 3) encendidos normales y cortos (apilados: juntos son todos los encendidos del día)
  const azul = css("--serie-1");
  graf.g3 = new Chart($("hs-g3"), { type: "bar", data: { labels: labs, datasets: [
    { label: "Normales", data: a.dias.map((r) => r.enc - r.cortos), backgroundColor: azul, stack: "e" },
    { label: "Cortos", data: a.dias.map((r) => r.cortos), backgroundColor: rojo, stack: "e" }] },
    options: { ...opc((v) => v), scales: { x: { stacked: true, grid: { display: false }, ticks: { maxTicksLimit: 8, maxRotation: 0, color: css("--texto-2") } },
                                           y: { stacked: true, beginAtZero: true, grid: { color: css("--rejilla") }, ticks: { precision: 0, color: css("--texto-2") } } } } });
  $("hs-l3").innerHTML = ley([[azul, "Normales"], [rojo, `Cortos (menos de ${num(cfg.minCorto, 0)} min)`]]);
  // lectura en palabras (mismas reglas que la guía)
  const otros = st.Q.filter((y) => y.q !== x.q && y.a.dias.length), otrosSuben = otros.filter((y) => y.a.valSube).length;
  const L = [];
  if (a.valSube) L.push(`Para sostener la temperatura, la válvula pasó de abrir <b>${num(a.trV.inicio, 0)} % a ${num(a.trV.final, 0)} %</b>` +
    (otros.length ? (otrosSuben >= Math.max(1, otros.length / 2) ? ` — <b>también suben ${otrosSuben} de ${otros.length} quemadores más</b>: puede ser algo común (carga, clima, presión de gas), no este quemador.` : `, y los demás quemadores siguen estables.`) : "."));
  for (const l of a.llamas) if (real(l.tr) && l.tr.m < 0) L.push(`«${esc(l.s.nombre)}» bajó de <b>${num(l.tr.inicio, 0)} % a ${num(l.tr.final, 0)} %</b>.`);
  if (a.cortos >= ALERTA) L.push(`Hubo <b>${a.cortos} encendidos cortos</b> en el periodo.`);
  if (a.bajadas >= ALERTA) L.push(`Hubo <b>${a.bajadas} bajadas de llama</b> estando activo.`);
  const principal = a.llamaBaja.filter((l) => !l.s.piloto), piloto = a.llamaBaja.filter((l) => l.s.piloto);
  let donde = "";
  const uvUno = a.llamas.length >= 2 && !a.llamas.some((l) => l.s.piloto) && a.llamaBaja.length === 1 && a.llamas.filter((l) => l.tr.estado !== "pocos").length >= 2;
  if (a.valSube && a.llamaBaja.length) donde = "Juntas, apuntan al suministro de gas o a la combustión de este quemador (presión, boquilla, relación aire/gas).";
  else if (a.valSube) donde = "Con la llama estable, apunta a pérdidas de calor de la zona (aislamiento, puerta, extracción) o al actuador de la válvula.";
  else if (uvUno) donde = "Baja un solo sensor de llama y el otro no: apunta a ese sensor o a su visor, no a la llama.";
  else if (piloto.length && !principal.length) donde = "Baja la piloto: revisa el encendido (electrodo de ignición, gas del piloto).";
  else if (a.llamaBaja.length) donde = "Con la válvula estable, apunta al sensor o al visor sucio.";
  if (a.cortos >= ALERTA && !donde) donde = "Los encendidos cortos que se repiten apuntan al encendido: electrodo, piloto o sensor de llama.";
  if (donde) L.push(donde);
  if (!L.length) L.push("Sin cambios de cuidado: la válvula para sostener la temperatura y la llama no tienen una tendencia real en la dirección mala, y no se repiten encendidos cortos ni bajadas de llama.");
  if (a.valSube) L.push(`<span class="nota">Si en esos días aumentó mucho la carga del horno o hizo más frío, la válvula también sube aunque el quemador esté bien.</span>`);
  $("hs-lect").innerHTML = L.join(" ");
  const kv = [["Válvula en régimen", a.trV.ajuste ? `${num(a.trV.inicio, 0)} → ${num(a.trV.final, 0)} % (${a.trV.estado === "plana" ? "Estable" : real(a.trV) ? (a.trV.m > 0 ? "▲ Sube" : "▼ Baja") + " · " + ptsDia(a.trV) : "pocos días"})` : "pocos días"],
    ...a.llamas.map((l) => [l.s.nombre, l.tr.ajuste ? `${num(l.tr.inicio, 0)} → ${num(l.tr.final, 0)} % (${l.tr.estado === "plana" ? "Estable" : real(l.tr) ? (l.tr.m > 0 ? "▲ Sube" : "▼ Baja") + " · " + ptsDia(l.tr) : "pocos días"})` : "pocos días"]),
    ["Encendidos cortos", `${a.cortos} en el periodo (los demás quemadores: ${otros.length ? Math.min(...otros.map((y) => y.a.cortos)) + " a " + Math.max(...otros.map((y) => y.a.cortos)) : "–"})`],
    ["Bajadas de llama", `${a.bajadas} en el periodo`]];
  $("hs-kv").innerHTML = kv.map(([k, v]) => `<dt>${esc(k)}</dt><dd>${v}</dd>`).join("");
}

// ======================= ARRANQUES: tiempo en llegar al set point =======================
// /api/hornos/<clave>/arranques: cada arranque en frío (primer quemador después de 30 min o más con todos apagados),
// cuánto tarda el promedio de las zonas en entrar a ± tolerancia del set point y quedarse 5 min. Aquí: resumen,
// tendencia de la velocidad (misma recta y regla de Tendencias) y las dos gráficas.
const EST_ARR = { ok: "Llegó", tibio: "Ya estaba en temperatura", apagado: "Se apagó antes de llegar", nollego: "No llegó en 3 h", sindato: "Sin datos de temperatura" };
const hhmm = (ms) => new Date(ms).toLocaleTimeString(LOC, { hour: "2-digit", minute: "2-digit", hour12: false });
const isoMs = (ms) => isoF(new Date(ms - 7 * 3600e3));          // día de producción del arranque
const fArr = (ms) => `${diaCorto(isoMs(ms))} ${hhmm(ms)}`;
const minTxt = (m) => (esNum(m) ? (m >= 60 ? `${Math.floor(m / 60)} h ${m % 60} min` : `${m} min`) : "–");
async function cargarArr() {
  const { desde, hasta } = periodo(), k = `${st.maq}|${desde}|${hasta}`;
  marcar();
  if (st.arr[k] && Date.now() - st.arr[k]._t < 300_000) { pintarArr(st.arr[k]); return; }
  $("hs-estado").textContent = "Buscando arranques…";
  try {
    const d = await pedir(`/api/hornos/${st.maq}/arranques?desde=${desde}&hasta=${hasta}`);
    d._t = Date.now(); st.arr[k] = d; $("hs-error").hidden = true;
    if (st.vista === "arr" && `${st.maq}|${periodo().desde}|${periodo().hasta}` === k) pintarArr(d);
  } catch (e) {
    $("hs-error").hidden = false; $("hs-error").textContent = "No se pudieron leer los arranques: " + e.message; $("hs-estado").textContent = "";
  }
}
function analizarArr(d) {
  const A = [...(d.arranques || [])].sort((a, b) => a.t0 - b.t0);
  const ok = A.filter((a) => a.estado === "ok" && esNum(a.vel));
  const tr = tend(ok.map((a) => ({ dia: isoMs(a.t0), v: a.vel })));
  // zona que más tarda: la que más veces es la última, y cuántos minutos después de la mediana de las demás
  const cuenta = {}, atraso = {};
  for (const a of ok) {
    const zs = (a.zonas || []).filter((z) => esNum(z.min)); if (zs.length < 2 || !a.zonaLenta) continue;
    const otros = zs.filter((z) => z.n !== a.zonaLenta.n).map((z) => z.min).sort((x, y) => x - y);
    const med = otros[Math.floor(otros.length / 2)];
    cuenta[a.zonaLenta.n] = (cuenta[a.zonaLenta.n] || 0) + 1;
    (atraso[a.zonaLenta.n] ??= []).push(a.zonaLenta.min - med);
  }
  const zl = Object.entries(cuenta).sort((x, y) => y[1] - x[1])[0];
  const media = (xs) => (xs.length ? xs.reduce((s, x) => s + x, 0) / xs.length : null);
  return { A, ok, tr, ult: A[A.length - 1] || null, ultOk: ok[ok.length - 1] || null,
           minProm: media(ok.map((a) => a.min)), velProm: media(ok.map((a) => a.vel)),
           zona: zl ? { n: +zl[0], veces: zl[1], de: ok.length, atraso: media(atraso[zl[0]]) } : null };
}
function pintarArr(d) {
  const R = analizarArr(d), u = d.config.unidad || "°", tol = d.config.tolerancia, M = d.maquina;
  $("hs-estado").textContent = `${diaCorto(periodo().desde)} a ${diaCorto(periodo().hasta)} · ${M.nombre}`;
  $("ha-nota").innerHTML = (d.aviso ? `<span class="hs-rojo">${esc(d.aviso)}</span> ` : "") +
    `Cada vez que el horno arranca en frío: cuánto tarda el promedio de las zonas en entrar a ±${num(tol, 0)}${esc(u)} del set point y quedarse ahí ${d.config.dentro} min.`;
  const tile = (l, v, s, c = "") => `<div class="tile"><span class="t-label">${l}</span><span class="t-valor ${c}">${v}</span><span class="t-sub">${s}</span></div>`;
  const U = R.ultOk, tr = R.tr, real2 = real(tr);
  const lento = real2 && tr.m < 0, rapido = real2 && tr.m > 0;
  const ultimoLento = U && esNum(R.velProm) && R.ok.length >= 3 && U.vel < R.velProm * 0.9;
  $("ha-tiles").innerHTML =
    tile("Último arranque", U ? minTxt(U.min) : "–", U ? `${fArr(U.t0)} → ${hhmm(U.llegaMs)} · de ${num(U.tIni, 0)}${u} a ${num(U.sp, 0)}${u}` : "ninguno que llegara en el periodo", ultimoLento ? "hs-amb" : "") +
    tile("Velocidad de calentamiento", U ? `${num(U.vel, 1)} ${u}/min` : "–", U ? (ultimoLento ? "más lento que el promedio del periodo" : "no depende de qué tan frío estaba") : "", ultimoLento ? "hs-amb" : "") +
    tile(`Promedio ${st.dias} días`, esNum(R.minProm) ? minTxt(Math.round(R.minProm)) : "–", `${R.ok.length} arranque${R.ok.length === 1 ? "" : "s"} que llegaron${esNum(R.velProm) ? ` · ${num(R.velProm, 1)} ${u}/min` : ""}`) +
    tile("Tendencia", tr.estado === "pocos" ? "Pocos arranques" : lento ? "▼ Más lento" : rapido ? "▲ Más rápido" : "● Estable",
         tr.estado === "pocos" ? `hacen falta 7 (hay ${R.ok.length})` : real2 ? `${sg(tr.m, 2)} ${u}/min por arranque · señal÷ruido ${num(Math.abs(tr.t), 1)}` : "sin tendencia clara", lento ? "hs-amb" : "") +
    tile("Zona que más tarda", R.zona ? `Zona ${R.zona.n}` : "–", R.zona ? `la última en ${R.zona.veces} de ${R.zona.de}${esNum(R.zona.atraso) ? ` · ~${num(R.zona.atraso, 0)} min después que las demás` : ""}` : "");
  // tabla (lo más nuevo arriba)
  const filas = [...R.A].reverse();
  $("ha-n").textContent = `· ${R.A.length} en el periodo`;
  $("ha-tb").innerHTML = !filas.length ? `<tr><td colspan="7" class="vacio">No hubo arranques en el periodo (el horno no estuvo ${d.config.minSinQuemadores} min o más con todos los quemadores apagados).</td></tr>`
    : filas.map((a) => {
      const lentoA = a.estado === "ok" && esNum(R.velProm) && R.ok.length >= 3 && a.vel < R.velProm * 0.9;
      return `<tr data-t="${a.t0}" class="${st.aSel === a.t0 ? "sel" : ""}" tabindex="0"><td><b>${fArr(a.t0)}</b>${a.estado !== "ok" ? `<span class="pv-sub">${EST_ARR[a.estado] || a.estado}</span>` : ""}</td>
        <td class="num">${num(a.tIni, 0)}${u}</td><td class="num">${num(a.sp, 0)}${u}</td>
        <td class="num">${a.estado === "ok" ? `<b>${minTxt(a.min)}</b><span class="pv-sub">${hhmm(a.llegaMs)}</span>` : `<span class="nota">${a.estado === "tibio" ? "—" : "no llegó"}</span>`}</td>
        <td class="num ${lentoA ? "hs-amb" : ""}">${a.estado === "ok" ? `${num(a.vel, 1)} ${u}/min` : "–"}</td>
        <td>${a.zonasSinLlegar?.length ? `<span class="hs-rojo">Zona ${a.zonasSinLlegar.join(", ")} no llegó</span>` : a.zonaLenta ? `Zona ${a.zonaLenta.n} · ${minTxt(a.zonaLenta.min)}` : "–"}</td>
        <td>${a.quemadores.activos} de ${a.quemadores.total} activos</td></tr>`;
    }).join("");
  document.querySelectorAll("#ha-tb tr[data-t]").forEach((r) => {
    r.onclick = () => { st.aSel = +r.dataset.t; pintarArr(d); };
    r.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); st.aSel = +r.dataset.t; pintarArr(d); } };
  });
  $("ha-ley").innerHTML = `<b>Arranque</b> = el primer quemador se enciende después de ${d.config.minSinQuemadores} min o más con todos apagados. ` +
    `<b>Velocidad</b> = (temperatura al llegar − temperatura al arrancar) ÷ minutos: así se comparan arranques fríos y tibios. ` +
    `<b>Zona más lenta</b> = la última en llegar a ${num(tol, 0)}${esc(u)} de su set point. En ámbar: 10 % o más lento que el promedio del periodo. ` +
    `Si una zona se queda atrás siempre, suele ser ese quemador (boquilla, válvula, llama) o pérdidas de esa zona.`;
  if (!R.A.some((a) => a.t0 === st.aSel)) st.aSel = (R.ultOk || R.ult)?.t0 ?? null;
  graficasArr(d, R);
}
function graficasArr(d, R) {
  destruir("a1"); destruir("a2");
  const u = d.config.unidad || "°", tol = d.config.tolerancia, t2 = css("--texto-2"), rej = css("--rejilla"), negro = css("--texto");
  const opc = (fy, x) => ({ responsive: true, maintainAspectRatio: false, animation: false, interaction: { mode: "index", intersect: false },
    plugins: { legend: { display: false }, tooltip: { filter: (c) => !c.dataset._banda, callbacks: { label: (c) => c.parsed.y == null ? null : ` ${c.dataset.label}: ${fy(c.parsed.y)}` } } },
    scales: { x: { grid: { display: false }, ticks: { maxTicksLimit: 8, maxRotation: 0, color: t2, ...(x || {}) } }, y: { grid: { color: rej }, grace: "6%", ticks: { color: t2, callback: fy } } } });
  const a = R.A.find((x) => x.t0 === st.aSel);
  if (a) {
    const S = a.serie, n = S.prom.length, labs = Array.from({ length: n }, (_, i) => S.desde + i);
    $("ha-g1-tit").textContent = `Arranque del ${fArr(a.t0)}`;
    $("ha-g1-sub").textContent = `${EST_ARR[a.estado] || ""}${a.estado === "ok" ? ` a las ${hhmm(a.llegaMs)} (${minTxt(a.min)})` : ""} · promedio de las zonas${S.lenta ? ` y la zona ${S.lenta.n} (la más lenta)` : ""} contra el set point`;
    const verde = css("--ho-c2") || "#178a6e", mor = "#6b4fd8";
    const ds = [
      { label: "_alto", data: S.sp.map((v) => (v == null ? null : v + tol)), borderWidth: 0, pointRadius: 0, fill: "+1", backgroundColor: rgba(css("--texto-3"), 0.12), _banda: true },
      { label: "_bajo", data: S.sp.map((v) => (v == null ? null : v - tol)), borderWidth: 0, pointRadius: 0, _banda: true },
      { label: "Set point", data: S.sp, borderColor: t2, borderDash: [6, 4], borderWidth: 1.6, pointRadius: 0 },
      { label: "Promedio", data: S.prom, borderColor: negro, backgroundColor: negro, borderWidth: 3, pointRadius: 0 },
    ];
    if (S.lenta) ds.push({ label: `Zona ${S.lenta.n}`, data: S.lenta.pv, borderColor: verde, backgroundColor: verde, borderWidth: 2, pointRadius: 0 });
    const marca = { id: "haMarca", afterDatasetsDraw(ch) {
      if (a.estado !== "ok") return;
      const x = ch.scales.x.getPixelForValue(a.min - S.desde), ar = ch.chartArea, c = ch.ctx;
      c.save(); c.strokeStyle = mor; c.lineWidth = 1.5; c.beginPath(); c.moveTo(x, ar.top); c.lineTo(x, ar.bottom); c.stroke();
      c.font = `600 11.5px ${getComputedStyle(document.body).fontFamily}`; const txt = `${hhmm(a.llegaMs)} · ${minTxt(a.min)}`, w = c.measureText(txt).width + 12;
      const xx = Math.min(x + 6, ar.right - w); c.fillStyle = mor; c.fillRect(xx, ar.bottom - 30, w, 20); c.fillStyle = "#fff"; c.textBaseline = "middle"; c.fillText(txt, xx + 6, ar.bottom - 20); c.restore(); } };
    graf.a1 = new Chart($("ha-g1"), { type: "line", data: { labels: labs, datasets: ds }, plugins: [marca],
      options: opc((v) => num(v, 0) + u, { callback(v) { const m = this.getLabelForValue(v); return m === 0 ? hhmm(a.t0) : m % 30 === 0 ? (m > 0 ? "+" : "") + m + " min" : ""; }, autoSkip: false }) });
    $("ha-l1").innerHTML = `<span><i class="guion" style="color:${negro}"></i>Promedio de las zonas</span>` + (S.lenta ? `<span><i class="guion" style="color:${verde}"></i>Zona ${S.lenta.n}</span>` : "") +
      `<span><i class="guion" style="color:${t2}"></i>Set point ± ${num(tol, 0)}${esc(u)}</span>` + (a.estado === "ok" ? `<span><i class="guion" style="color:${mor}"></i>Entra a tolerancia</span>` : "");
  } else { $("ha-g1-tit").textContent = "Arranque"; $("ha-g1-sub").textContent = "Escoge un arranque en la tabla."; $("ha-l1").innerHTML = ""; }
  // velocidades
  const ok = R.ok, azul = css("--serie-1"), amb = css("--te-amar") || "#d29a00", tr = R.tr;
  if (ok.length) {
    const labs = ok.map((x) => diaCorto(isoMs(x.t0)));
    const ds = [{ label: "Velocidad", data: ok.map((x) => x.vel), showLine: false, pointRadius: ok.map((x) => (x.t0 === st.aSel ? 6 : 4)),
      pointBackgroundColor: ok.map((x) => (x.t0 === st.aSel ? amb : azul)), borderColor: azul }];
    if (tr.ajuste) ds.push({ label: "Tendencia", data: tr.ajuste, borderColor: css("--te-tend") || t2, borderDash: [6, 4], borderWidth: 1.6, pointRadius: 0 });
    graf.a2 = new Chart($("ha-g2"), { type: "line", data: { labels: labs, datasets: ds }, options: opc((v) => num(v, 1) + " " + u + "/min") });
    $("ha-l2").innerHTML = `<span><i class="punto" style="background:${azul}"></i>${u}/min de cada arranque</span>` + (tr.ajuste ? `<span><i class="guion" style="color:${css("--te-tend") || t2}"></i>Tendencia${real(tr) ? "" : " (sin tendencia clara)"}</span>` : "") +
      `<span><i class="punto" style="background:${amb}"></i>El escogido</span>`;
  } else $("ha-l2").innerHTML = `<span class="nota">Todavía no hay arranques que llegaran al set point en el periodo.</span>`;
}
/** Para el resumen del turno: los arranques de un horno en un día (con el promedio de los últimos 30 días). */
window.ArranquesHornos = { analizar: analizarArr };

// ---------- arranque (lo llama hornos.js al abrir GAT > Tendencias)
let iniciado = false;
window.mostrarSaludHornos = (u, maqs) => {
  if (!iniciado) {
    iniciado = true;
    document.querySelectorAll("#hs-dias button").forEach((b) => (b.onclick = () => { st.dias = +b.dataset.dias; guardar("dias", st.dias); cargar(); }));
    document.querySelectorAll("#hs-vista button").forEach((b) => (b.onclick = () => { st.vista = b.dataset.v; guardar("vista", st.vista); cargar(); }));
    window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { if (!$("hs-main").hidden) cargar(); });
  }
  st.u = u; st.maqs = maqs.filter((m) => true);
  if (!st.maqs.some((m) => m.clave === st.maq)) st.maq = st.maqs.find((m) => m.clave === leer("maq"))?.clave || st.maqs[st.maqs.length - 1]?.clave || null;
  $("hs-titulo").firstChild.textContent = `Tendencias de los quemadores · ${st.maqs[0]?.grupo || st.maqs[0]?.nombre || ""} `;
  cargar();
};
})();
