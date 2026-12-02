/* Pestaña Motores – corriente de los motores. Solo pide datos a /api/motores/... y los dibuja.
   Va en su propio bloque para no chocar con los nombres de app.js. */
(() => {
"use strict";

// ===================== cómo decide la página el color =====================
const EST = {   // clase CSS z-* pone el color (claro y oscuro)
  peligro:     { t: "Peligro",     ic: "▲", z: "peligro", orden: 5 },
  observacion: { t: "Observación", ic: "!", z: "obs",     orden: 4 },
  sinUmbral:   { t: "Sin umbral",  ic: "?", z: "sin",     orden: 3 },
  arrancando:  { t: "Arrancando",  ic: "↗", z: "arr",     orden: 2 },
  normal:      { t: "Normal",      ic: "✓", z: "normal",  orden: 1 },
  parado:      { t: "Parado",      ic: "■", z: "parado",  orden: 0 },
};
const hhmm = (ms) => new Date(ms).toLocaleTimeString("es-MX", { hour: "2-digit", minute: "2-digit", hour12: false });
const hhmmss = (ms) => new Date(ms).toLocaleTimeString("es-MX", { hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false });
const tieneUmbral = (m) => m.amarillo != null && m.rojo != null && m.bajo != null;

function zonaCruda(m, v, ms, arranque) {
  if (v <= m.ampMarcha) return "parado";
  if (arranque != null && ms - arranque < m.bloqueoArranqueS * 1000) return "arrancando";
  if (!tieneUmbral(m)) return "sinUmbral";
  if (v >= m.rojo || v < m.bajo) return "peligro";
  if (v >= m.amarillo) return "observacion";
  return "normal";
}
// Estado que se muestra al final de la ventana (hasta) y desde cuándo.
function estadoMotor(m, lecturas, hasta) {
  const segs = []; let arranque = null, previo = null;
  const pon = (ini, fin, zona) => {
    if (fin <= ini && segs.length) return;
    const u = segs[segs.length - 1];
    if (u && u.zona === zona) u.fin = fin; else segs.push({ ini, fin, zona });
  };
  lecturas.forEach(([ms, v], i) => {
    if (previo != null && previo <= m.ampMarcha && v > m.ampMarcha) arranque = ms;
    previo = v;
    const fin = i + 1 < lecturas.length ? lecturas[i + 1][0] : hasta;
    const z = zonaCruda(m, v, ms, arranque);
    if (z === "arrancando" && arranque + m.bloqueoArranqueS * 1000 < fin) {   // el valor sigue después del bloqueo
      const corte = arranque + m.bloqueoArranqueS * 1000;
      pon(ms, corte, "arrancando"); pon(corte, fin, zonaCruda(m, v, corte, null));
    } else pon(ms, fin, z);
  });
  let estado = "normal", desde = segs.length ? segs[0].ini : hasta;
  for (const s of segs) {
    const alerta = s.zona === "peligro" || s.zona === "observacion";
    if (alerta && s.fin - s.ini < m.retardoS * 1000) continue;     // no se sostuvo: no cambia lo que se ve
    if (s.zona !== estado) { estado = s.zona; desde = s.ini; }
  }
  const ultimo = lecturas.length ? lecturas[lecturas.length - 1][1] : null;
  return { estado, desde, valor: ultimo };
}
function estadoIntervalo(m, prom, max, min) {
  if (max == null) return null;
  if (max <= m.ampMarcha) return "parado";
  if (!tieneUmbral(m)) return "sinUmbral";
  if (max >= m.rojo || (min > m.ampMarcha && min < m.bajo)) return "peligro";
  if (max >= m.amarillo) return "observacion";
  return "normal";
}
function escala(m, v) {
  // rojo × 1.25 (o el valor × 1.4 sin umbral), pero sin que el valor se salga de la escala
  const x = Math.max(tieneUmbral(m) ? m.rojo * 1.25 : Math.max(1, (v || 0) * 1.4), (v || 0) * 1.1);
  return x < 20 ? Math.ceil(x) : Math.ceil(x / 5) * 5;
}


// =====================================================================================
//  Pantalla
// =====================================================================================
const $ = (id) => document.getElementById(id);
const css = (n) => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const nombre = (m) => m.codigo.replace(/^Corriente_/, "").replace(/_/g, " ");
const plc = (m) => (m.nombreTagPlc || "").split(":")[0];
const MIN = 60_000;
EST.sinDato = { t: "Sin lecturas", ic: "–", z: "sin", orden: 3 };

async function pedir(url) {
  let r, d = null;
  try { r = await fetch(url, { cache: "no-store" }); }
  catch { throw new Error("No hay conexión con la página (¿está encendida la compu que la publica?)."); }
  try { d = await r.json(); } catch { /* sin cuerpo */ }
  if (!d) throw new Error(`Error ${r.status} de la página.`);
  if (!r.ok || d.ok === false) throw new Error(d.error || d.mensaje || `Error ${r.status}`);
  return d;
}

// ---------- errores de la pestaña (no rompen la pantalla: se dejan los últimos datos)
const errores = new Map();
function marcar(origen, error) {
  if (error) errores.set(origen, error.message); else errores.delete(origen);
  const av = $("mo-error");
  av.hidden = !errores.size;
  av.textContent = errores.size ? "No se pudo actualizar la corriente de los motores: " + [...new Set(errores.values())].join(" · ") +
    (datos ? " Se muestran los últimos datos que llegaron." : "") : "";
}

// ---------- velocímetro SVG
function gauge(m, e) {
  const cx = 120, cy = 108, r = 84, A0 = 150, AR = 240, max = escala(m, e.valor);
  const ang = (v) => A0 + AR * Math.min(1, Math.max(0, v / max));
  const pt = (a, rr) => [cx + rr * Math.cos(a * Math.PI / 180), cy + rr * Math.sin(a * Math.PI / 180)];
  const arco = (v1, v2, color, op = 1) => {
    const a1 = ang(v1), a2 = ang(v2); if (a2 - a1 < 0.2) return "";
    const [x1, y1] = pt(a1, r), [x2, y2] = pt(a2, r);
    return `<path d="M${x1.toFixed(1)} ${y1.toFixed(1)} A${r} ${r} 0 ${a2 - a1 > 180 ? 1 : 0} 1 ${x2.toFixed(1)} ${y2.toFixed(1)}" stroke="var(${color})" stroke-opacity="${op}" stroke-width="15" fill="none"/>`;
  };
  const parado = e.estado === "parado", sinValor = e.valor == null, op = parado ? 0.25 : 1;
  let s = `<svg viewBox="0 0 240 178" role="img" aria-label="${esc(nombre(m))}: ${sinValor ? "sin lecturas" : e.valor.toFixed(2) + " A"}, ${EST[e.estado].t}">`;
  if (tieneUmbral(m)) {
    s += arco(0, m.bajo, "--g-rojo", op) + arco(m.bajo, m.amarillo, "--g-verde", op) + arco(m.amarillo, m.rojo, "--g-amar", op) + arco(m.rojo, max, "--g-rojo", op);
    for (const u of [m.bajo, m.amarillo, m.rojo]) {
      const [x1, y1] = pt(ang(u), r - 9), [x2, y2] = pt(ang(u), r + 9);
      s += `<line x1="${x1}" y1="${y1}" x2="${x2}" y2="${y2}" stroke="var(--superficie)" stroke-width="2"/>`;
    }
  } else s += arco(0, max, "--g-gris");
  for (const [v, anchor] of [[0, "start"], [max, "end"]]) {
    const [x, y] = pt(ang(v), r);
    s += `<text x="${x + (anchor === "start" ? -6 : 6)}" y="${y + 18}" font-size="11" fill="var(--texto-3)" text-anchor="${anchor}">${v}</text>`;
  }
  if (!parado && !sinValor) {
    const [x, y] = pt(ang(e.valor), r - 4);
    s += `<line x1="${cx}" y1="${cy}" x2="${x.toFixed(1)}" y2="${y.toFixed(1)}" stroke="var(--aguja)" stroke-width="3.5" stroke-linecap="round"/><circle cx="${cx}" cy="${cy}" r="7" fill="var(--aguja)"/>`;
  } else s += `<circle cx="${cx}" cy="${cy}" r="5" fill="var(--borde)"/>`;
  s += `<text x="${cx}" y="${cy + 40}" font-size="26" font-weight="600" text-anchor="middle" fill="var(${parado || sinValor ? "--texto-3" : "--texto"})">${sinValor ? "–" : e.valor.toFixed(2)}<tspan font-size="15" font-weight="400" dx="4">A</tspan></text>`;
  return s + "</svg>";
}

// ---------- estado de todos los motores (cada 60 s)
let datos = null, estados = [], sel = null, horasSel = 24, primeraVez = true;

async function cargarEstado() {
  try {
    const d = await pedir("/api/motores/estado");
    datos = d;
    pintarEstado();
    marcar("estado");
  } catch (e) { marcar("estado", e); }
}

function pintarEstado() {
  const d = datos, hasta = d.hasta, ini = hasta == null ? null : hasta - d.minutosVentana * MIN;
  $("mo-titulo").textContent = `Corriente de motores — máquina ${d.maquina}`;
  const ok = d.colector === "OK", base = d.ultimoEnvio ?? hasta;
  $("mo-datos").innerHTML = hasta == null ? "Sin lecturas en los últimos 3 días"
    : `Datos hasta <b>${hhmmss(hasta)}</b>` + (base != null ? ` · Siguiente lote ~${hhmm(base + d.envioS * 1000)}` : "") +
      ` · colector ${esc(d.colector ?? "no encontrado")}`;

  // aviso amarillo: colector no OK o datos más viejos de lo normal
  const tarde = hasta == null || d.ahora - hasta > 2 * d.envioS * 1000 + 5 * MIN;
  const aa = $("mo-aviso");
  aa.hidden = ok && !tarde;
  if (!aa.hidden) {
    const hace = hasta == null ? "no hay lecturas recientes" : `la última lectura es de hace ${Math.round((d.ahora - hasta) / MIN)} min`;
    aa.innerHTML = `<b>Los datos pueden estar atrasados.</b> ` +
      (ok ? "" : `El colector reporta ${esc(d.colector ?? "que no existe")} y `) + `${hace} (se espera una cada ${Math.round(d.envioS / 60)} min).`;
  }

  // estado de cada motor
  estados = d.motores.map((m) => {
    if (!m.lecturas.length || hasta == null) return { estado: "sinDato", desde: null, valor: null };
    return estadoMotor(m, m.lecturas, hasta);
  });

  // resumen
  const grupos = [["peligro", "Peligro", ["peligro"]], ["observacion", "Observación", ["observacion"]],
                  ["normal", "Normal", ["normal", "arrancando"]], ["parado", "Parados", ["parado"]],
                  ["sinUmbral", "Sin umbral", ["sinUmbral", "sinDato"]]];
  $("mo-res").innerHTML = grupos.map(([k, t, ks]) => {
    const lista = d.motores.map((m, i) => [m, estados[i]]).filter(([, e]) => ks.includes(e.estado))
      .map(([m, e]) => esc(nombre(m)) + (e.estado === "arrancando" ? " (arrancando)" : e.estado === "sinDato" ? " (sin lecturas)" : ""));
    return `<div class="tile borde-${EST[k].z}"><span class="t-label"><span class="z z-${EST[k].z}" style="padding:0 7px">${EST[k].ic}</span> ${t}</span>
      <span class="t-valor">${lista.length}</span><span class="t-sub">${lista.join(", ") || "—"}</span></div>`;
  }).join("");

  // velocímetros
  const FASE = { aprendiendo: "Aprendiendo", provisional: "Provisional" };
  $("mo-grid").innerHTML = !d.motores.length
    ? `<div class="panel cm-vacio" style="grid-column:1/-1">No hay motores con umbral para la máquina ${d.maquina} (telemetria.v_umbrales_vigentes).</div>`
    : d.motores.map((m, i) => {
      const e = estados[i], s = EST[e.estado];
      const desde = e.desde == null ? "" : e.desde < ini ? `desde antes de ${hhmm(ini)}` : `desde ${hhmm(e.desde)}`;
      const fase = m.fase === "fijo" || !m.fase ? "" : m.fase === "manual" ? "Manual · umbrales puestos a mano"
                 : `${FASE[m.fase] ?? esc(m.fase)} · ${m.diasDatos ?? 0} de ${m.diasObjetivo ?? "?"} días`;
      const umb = tieneUmbral(m)
        ? `<span><i style="background:var(--g-rojo)"></i>bajo ${m.bajo.toFixed(1)} A</span><span><i style="background:var(--g-amar)"></i>amarillo ${m.amarillo.toFixed(1)} A</span><span><i style="background:var(--g-rojo)"></i>rojo ${m.rojo.toFixed(1)} A</span>`
        : `<span style="color:var(--texto-3)">los umbrales se calculan al terminar de aprender</span>`;
      return `<div class="panel cm-g${m.tagId === sel ? " sel" : ""}" data-tag="${m.tagId}" tabindex="0" title="Ver la gráfica de ${esc(nombre(m))}">
        <div class="cm-g-cab"><h3>${esc(nombre(m))}</h3><span class="tag">${esc(plc(m))}</span></div>
        ${gauge(m, e)}
        <div class="cm-g-pie"><span class="z z-${s.z}">${s.ic} ${s.t}</span><span class="nota" style="margin:0">${desde}</span></div>
        <div class="cm-umb">${umb}</div>${fase ? `<div class="cm-fase">${fase}</div>` : ""}</div>`;
    }).join("");
  document.querySelectorAll("#mo-grid .cm-g").forEach((g) => {
    const elegir = () => { elegirMotor(+g.dataset.tag); $("mo-det-panel").scrollIntoView({ behavior: "smooth", block: "start" }); };
    g.onclick = elegir;
    g.onkeydown = (ev) => { if (ev.key === "Enter" || ev.key === " ") { ev.preventDefault(); elegir(); } };
  });

  // botones de motor arriba de la gráfica
  $("mo-motores").innerHTML = d.motores.map((m, i) =>
    `<button type="button" data-tag="${m.tagId}" class="${m.tagId === sel ? "on" : ""}" title="${EST[estados[i].estado].t}">
       <span class="d d-${EST[estados[i].estado].z}"></span>${esc(nombre(m))}</button>`).join("");
  document.querySelectorAll("#mo-motores button").forEach((b) => (b.onclick = () => elegirMotor(+b.dataset.tag)));

  // al cargar: el motor en peor estado
  if (primeraVez && d.motores.length) {
    primeraVez = false;
    let peor = 0;
    estados.forEach((e, i) => { if (EST[e.estado].orden > EST[estados[peor].estado].orden) peor = i; });
    elegirMotor(d.motores[peor].tagId);
  }
}

function elegirMotor(tag) {
  sel = tag;
  document.querySelectorAll("#mo-grid .cm-g").forEach((g) => g.classList.toggle("sel", +g.dataset.tag === tag));
  document.querySelectorAll("#mo-motores button").forEach((b) => b.classList.toggle("on", +b.dataset.tag === tag));
  cargarSerie();
}

// ---------- gráfica de detalle (Chart.js)
const zonas = {   // franjas de umbral, zonas paradas y líneas punteadas
  id: "zonas",
  beforeDatasetsDraw(c, _, o) {
    const { ctx, chartArea: a, scales: { x, y } } = c; ctx.save();
    for (const [v1, v2, col, al] of o.franjas) {
      ctx.globalAlpha = al; ctx.fillStyle = col;
      const t = y.getPixelForValue(v2), b = y.getPixelForValue(v1);
      ctx.fillRect(a.left, Math.max(a.top, t), a.width, Math.min(a.bottom, b) - Math.max(a.top, t));
    }
    ctx.globalAlpha = 0.16; ctx.fillStyle = o.gris;
    for (const [d, h] of o.paradas) { const l = x.getPixelForValue(d), r = x.getPixelForValue(h); ctx.fillRect(l, a.top, Math.max(1, r - l), a.height); }
    ctx.restore();
  },
  afterDatasetsDraw(c, _, o) {
    const { ctx, chartArea: a, scales: { y } } = c; ctx.save(); ctx.font = "600 11px Segoe UI, system-ui, sans-serif";
    for (const [v, t, col] of o.lineas) {
      const py = y.getPixelForValue(v); if (py < a.top || py > a.bottom) continue;
      ctx.strokeStyle = col; ctx.fillStyle = col; ctx.setLineDash([5, 4]); ctx.lineWidth = 1.5;
      ctx.beginPath(); ctx.moveTo(a.left, py); ctx.lineTo(a.right, py); ctx.stroke();
      ctx.fillText(`${t} ${v.toFixed(1)} A`, a.left + 6, py + (t === "bajo" ? 13 : -5));
    }
    ctx.restore();
  },
};
let graf = null, ultimaSerie = null;

async function cargarSerie() {
  if (sel == null) return;
  const tag = sel, horas = horasSel;
  try {
    const s = await pedir(`/api/motores/serie?tagId=${tag}&horas=${horas}`);
    if (tag !== sel || horas !== horasSel) return;           // el usuario ya cambió de motor
    ultimaSerie = s;
    pintarSerie();
    marcar("serie");
  } catch (e) { marcar("serie", e); }
}

function pintarSerie() {
  const s = ultimaSerie, m = datos?.motores.find((x) => x.tagId === s?.tagId);
  if (!s || !m) return;
  const pts = s.puntos, horas = s.horas;
  $("mo-det-tit").textContent = `${nombre(m)} · ${plc(m)}`;
  $("mo-det-sub").textContent = pts.length
    ? `Promedio y máximo cada ${s.seg >= 60 ? s.seg / 60 + " min" : s.seg + " s"} · lo gris es tiempo parado · los cortes son huecos sin datos`
    : "Sin lecturas de este motor en los últimos 8 días";
  if (pts.length && !tieneUmbral(m))
    $("mo-det-sub").textContent += ` · sin líneas de umbral: el motor todavía no tiene umbrales (${m.fase || "aprendiendo"}, ${m.diasDatos ?? 0} de ${m.diasObjetivo ?? "?"} días)`;
  document.querySelectorAll("#mo-rangos button").forEach((b) => b.classList.toggle("on", +b.dataset.h === horas));

  const paradas = []; let ini = null;
  pts.forEach(([ms, , mx], k) => {
    const p = mx != null && mx <= m.ampMarcha;
    if (p && ini === null) ini = ms;
    if ((!p || k === pts.length - 1) && ini !== null) { paradas.push([ini, ms]); ini = null; }
  });
  const ymax = escala(m, Math.max(0, ...pts.map((x) => x[2] || 0)));
  const fmt = (ms) => horas > 24
    ? new Date(ms).toLocaleString("es-MX", { weekday: "short", day: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false })
    : new Date(ms).toLocaleString("es-MX", { day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false });
  if (graf) graf.destroy();
  if (!pts.length) { graf = null; return; }
  const t2 = css("--texto-2"), rej = css("--rejilla");
  graf = new Chart($("mo-det"), {
    type: "line",
    data: { datasets: [
      { label: "Promedio", data: pts.map((p) => ({ x: p[0], y: p[1] })), borderColor: css("--serie-1"), backgroundColor: css("--serie-1"),
        borderWidth: 2, pointRadius: 0, pointHoverRadius: 4, spanGaps: false, order: 1 },
      { label: "Máximo", data: pts.map((p) => ({ x: p[0], y: p[2] })), borderColor: css("--serie-antes"), backgroundColor: css("--serie-antes"),
        borderWidth: 1, pointRadius: 0, pointHoverRadius: 3, spanGaps: false, order: 2 } ] },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false, parsing: false, normalized: true,
      interaction: { mode: "index", intersect: false },
      scales: {
        x: { type: "linear", min: pts[0][0], max: pts[pts.length - 1][0], grid: { display: false }, border: { color: rej },
             afterBuildTicks: (ax) => {   // marcas en horas redondas
               const paso = (horas === 8 ? 1 : horas === 24 ? 2 : 24) * 3600e3, t = [], f = new Date(ax.min);
               f.setMinutes(0, 0, 0); if (horas > 24) f.setHours(0);
               for (let v = f.getTime(); v <= ax.max; v += paso) if (v >= ax.min) t.push({ value: v });
               ax.ticks = t; },
             ticks: { color: t2, autoSkip: false, maxRotation: 0,
                      callback: (v) => horas > 24 ? new Date(v).toLocaleDateString("es-MX", { weekday: "short", day: "2-digit" }) : hhmm(v) } },
        y: { min: 0, max: ymax, grid: { color: rej }, border: { display: false },
             title: { display: true, text: "Amperes", color: t2 }, ticks: { color: t2 } } },
      plugins: {
        legend: { position: "top", align: "end", labels: { color: t2, boxWidth: 12, boxHeight: 12 } },
        tooltip: { backgroundColor: css("--superficie"), titleColor: css("--texto"), bodyColor: t2, footerColor: css("--texto"),
          borderColor: rej, borderWidth: 1, padding: 10,
          callbacks: {
            title: (it) => fmt(it[0].parsed.x),
            label: (c) => ` ${c.dataset.label}: ${c.parsed.y == null ? "sin dato" : c.parsed.y.toFixed(2) + " A"}`,
            footer: (it) => {
              const p = pts[it[0].dataIndex];
              if (p[1] == null) return "Hueco: sin datos";
              const e = estadoIntervalo(m, p[1], p[2], p[3]);
              return `Estado: ${EST[e].ic} ${EST[e].t}`;
            } } },
        zonas: { gris: css("--texto-3"), paradas,
          franjas: tieneUmbral(m) ? [[m.amarillo, m.rojo, css("--g-amar"), 0.10], [m.rojo, ymax, css("--g-rojo"), 0.07], [0, m.bajo, css("--g-rojo"), 0.04]] : [],
          lineas: tieneUmbral(m) ? [[m.rojo, "rojo", css("--g-rojo")], [m.amarillo, "amarillo", css("--g-amar")], [m.bajo, "bajo", css("--g-rojo")]] : [] },
      },
    },
    plugins: [zonas],
  });
}
document.querySelectorAll("#mo-rangos button").forEach((b) => (b.onclick = () => { horasSel = +b.dataset.h; cargarSerie(); }));
window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { if (datos) pintarEstado(); pintarSerie(); });

// ---------- arranque: al abrir la pestaña; refresco cada 60 s solo si se está viendo
const visible = () => !document.hidden && !$("tab-motores").hidden && !document.body.classList.contains("en-menu");
async function refrescar() { await cargarEstado(); await cargarSerie(); }
let iniciado = false;
window.mostrarMotores = () => {
  if (!iniciado) {
    iniciado = true;
    cargarEstado();           // elige el motor en peor estado y carga su gráfica
    setInterval(() => { if (visible()) refrescar(); }, 60_000);
    document.addEventListener("visibilitychange", () => { if (visible() && datos) refrescar(); });
  } else if (datos) refrescar();
  if (graf) graf.resize();
};
})();
