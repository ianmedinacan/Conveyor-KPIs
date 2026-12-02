/* Pestañas Tendencias (Paint Line) – qué viene subiendo o bajando. Son dos: la de PRODUCCIÓN (grupo
   Producción) y la de MANTENIMIENTO (Mantenimiento > Phoenix), con la predicción de los motores a sus umbrales.
   Pide /api/tendencias (un valor por día de cada indicador) y aquí calcula la línea de tendencia y el ruido.
   Va en su propio bloque para no chocar con los nombres de app.js. */
(() => {
"use strict";

const $ = (id) => document.getElementById(id);
const css = (n) => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const LOC = "es-MX";
const DIAS = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];
const esNum = (v) => v !== null && v !== undefined && v !== "" && !isNaN(v);
const nf = {};
const num = (v, d = 1) => (esNum(v) ? (nf[d] ??= new Intl.NumberFormat(LOC, { minimumFractionDigits: d, maximumFractionDigits: d })).format(v) : "–");
const signo = (v, d = 1) => (esNum(v) ? (v > 0 ? "+" : v < 0 ? "−" : "±") + num(Math.abs(v), d) : "–");
function aFecha(s) { const [y, m, d] = s.slice(0, 10).split("-").map(Number); return new Date(y, m - 1, d); }
function iso(f) { const p = (x) => String(x).padStart(2, "0"); return `${f.getFullYear()}-${p(f.getMonth() + 1)}-${p(f.getDate())}`; }
function sumarDias(s, n) { const f = aFecha(s); f.setDate(f.getDate() + n); return iso(f); }
function diaCorto(s) { const f = aFecha(s); return `${DIAS[f.getDay()]} ${String(f.getDate()).padStart(2, "0")}/${String(f.getMonth() + 1).padStart(2, "0")}`; }
async function pedir(url) {
  let r;
  try { r = await fetch(url, { cache: "no-store" }); }
  catch { throw new Error("No hay conexión con la página (¿está encendida la compu que la publica?)."); }
  let d = null;
  try { d = await r.json(); } catch { /* sin cuerpo */ }
  if (!r.ok) throw new Error(d?.error || `Error ${r.status}`);
  return d;
}
const guardar = (k, v) => { try { localStorage.setItem("tend." + k, v); } catch { /* sin almacenamiento */ } };
const leer = (k) => { try { return localStorage.getItem("tend." + k); } catch { return null; } };

// ===================== reglas =====================
const MIN_CARRITOS = 5;        // días con menos carritos / ciclos no cuentan (fines de semana, arranques)
const MIN_DISPONIBLE = 60;     // telemetría: días con menos de 60 min disponibles (línea apagada) no cuentan
const MIN_HORAS_MOTOR = 3;     // motores: días con menos de 3 h en marcha no cuentan (arranques y medios días meten ruido)

/**
 * Recta por mínimos cuadrados sobre los días con datos (x = 0, 1, 2…: los días sin datos no cuentan).
 *   ruido (σ)         = √(suma de residuos² ÷ (n − 2))
 *   error de pendiente = σ ÷ √(suma de (x − x̄)²)
 *   señal ÷ ruido      = pendiente ÷ error.   2× o más = tendencia real (~95 %).
 */
function tendencia(puntos) {
  const n = puntos.length;
  const r = { n, puntos };
  if (n < 3) return { ...r, estado: "pocos" };
  const y = puntos.map((p) => p.v);
  const xm = (n - 1) / 2, ym = y.reduce((a, b) => a + b, 0) / n;
  let sxx = 0, sxy = 0;
  y.forEach((v, i) => { sxx += (i - xm) ** 2; sxy += (i - xm) * (v - ym); });
  const m = sxy / sxx, b = ym - m * xm;
  const ajuste = y.map((_, i) => b + m * i);
  const res = y.map((v, i) => v - ajuste[i]);
  const ss = res.reduce((a, e) => a + e * e, 0);
  const sigma = Math.sqrt(ss / (n - 2));
  const ee = sigma / Math.sqrt(sxx);
  const t = ee > 0 ? m / ee : (m === 0 ? 0 : Math.sign(m) * Infinity);
  const syy = y.reduce((a, v) => a + (v - ym) ** 2, 0);
  const estado = n < 7 ? "pocos" : Math.abs(t) < 2 ? "plana" : m > 0 ? "alza" : "baja";
  const ultimoRes = res[n - 1];
  return {
    ...r, m, b, ajuste, sigma, ee, t, estado,
    r2: syy > 0 ? 1 - ss / syy : null,
    inicio: ajuste[0], final: ajuste[n - 1],
    cambioPct: ajuste[0] ? (100 * (ajuste[n - 1] - ajuste[0])) / Math.abs(ajuste[0]) : null,
    promedio: ym,
    fuera: n >= 7 && sigma > 0 && Math.abs(ultimoRes) > 3 * sigma ? (ultimoRes > 0 ? "alto" : "bajo") : null,
  };
}

/** Juicio: { clase de la tarjeta, clase del chip, icono, texto }. mal = qué dirección es mala ("sube"/"baja"/null). */
function juicio(tr, def) {
  if (tr.estado === "pocos") return { c: "", z: "z-sin", ic: "●", tx: "Pocos días" };
  if (tr.estado === "plana") return { c: "", z: "z-sin", ic: "●", tx: "Estable" };
  const sube = tr.estado === "alza";
  const ic = sube ? "▲" : "▼", base = sube ? "Sube" : "Baja";
  if (!def.mal) return { c: "", z: "z-sin", ic, tx: base };
  const malo = (def.mal === "sube") === sube;
  if (malo) return { c: "mal", z: "z-peligro", ic, tx: `${base} · atención` };
  if (def.bienOpuesto === false) return { c: "", z: "z-sin", ic, tx: base };
  return { c: "bien", z: "z-normal", ic, tx: `${base} · mejora` };
}

// ===================== indicadores =====================
const car = (D) => D.carritos || [];
const par = (D) => D.paros?.por_dia || [];
const disponible = (x) => (+x.min_operando || 0) + (+x.min_no_operando || 0) + (+x.min_falla || 0);
const pts = (lista, filtro, valor) => lista.filter(filtro).filter((x) => esNum(valor(x))).map((x) => ({ dia: x.dia, v: +valor(x) }));

const PROD = [
  { k: "ciclo", t: "Ciclo carga → descarga", u: "min", d: 1, mal: "sube", sec: "ciclos",
    nota: "Promedio de los ciclos completos · día de descarga · igual que Ciclos largos",
    serie: (D) => pts(D.ciclos?.por_dia || [], (x) => +x.eventos >= MIN_CARRITOS, (x) => x.minutos_promedio) },
  { k: "piezas", t: "Piezas por día", u: "pzs", d: 0, mal: "baja", sec: "carritos",
    nota: "Piezas de los carritos con material descargados ese día (detalle por día del Tablero)",
    serie: (D) => pts(car(D), (x) => +x.cargas >= MIN_CARRITOS, (x) => x.piezas) },
  { k: "cargas", t: "Carritos con piezas", u: "", d: 0, mal: "baja", sec: "carritos",
    nota: "Carritos con material descargados ese día (sin PASS ni sin job)",
    serie: (D) => pts(car(D), (x) => +x.cargas >= MIN_CARRITOS, (x) => x.cargas) },
  { k: "costo", t: "Costo por pieza", u: "$", d: 2, mal: "sube", sec: "carritos", dinero: true,
    nota: "Costo por hora × horas con producción ÷ piezas · por hora de descarga (igual que el Tablero)",
    serie: (D) => pts(car(D), (x) => +x.cargas >= MIN_CARRITOS, (x) => x.costo_por_pieza) },
  { k: "vacios", t: "Carritos vacíos (PASS)", u: "%", d: 1, mal: "sube", sec: "carritos",
    nota: "PASS ÷ carritos cargados ese día · día de carga",
    serie: (D) => pts(car(D), (x) => +x.carritos >= MIN_CARRITOS, (x) => x.pct_vacios) },
  { k: "sinjob", t: "Carritos sin job", u: "%", d: 1, mal: "sube", sec: "carritos",
    nota: "Sin job (vacío o NULL) ÷ carritos cargados ese día · día de carga",
    serie: (D) => pts(car(D), (x) => +x.carritos >= MIN_CARRITOS, (x) => x.pct_sin_job) },
  { k: "dwell", t: "Dwell promedio", u: "min", d: 1, mal: null, sec: "carritos",
    nota: "dwell0 del PLC de los carritos descargados ese día (con los filtros de datos)",
    serie: (D) => pts(car(D), (x) => +x.dwell_cargas >= MIN_CARRITOS, (x) => x.dwell) },
  { k: "c_uso", t: "Uso de la estación de carga", u: "%", d: 1, mal: "baja", sec: "paros",
    nota: "Activa ÷ (activa + inactiva) · día de producción 07:00–07:00 · sin apagados (igual que Estaciones)",
    serie: (D) => pts(par(D), (x) => (+x.c_min_activa || 0) + (+x.c_min_inactiva || 0) >= MIN_DISPONIBLE, (x) => x.c_uso) },
  { k: "d_uso", t: "Uso de la estación de descarga", u: "%", d: 1, mal: "baja", sec: "paros",
    nota: "Activa ÷ (activa + inactiva) · día de producción 07:00–07:00 · sin apagados (igual que Estaciones)",
    serie: (D) => pts(par(D), (x) => (+x.d_min_activa || 0) + (+x.d_min_inactiva || 0) >= MIN_DISPONIBLE, (x) => x.d_uso) },
];
const MANT = [
  { k: "disp", t: "Disponibilidad", u: "%", d: 1, mal: "baja", sec: "paros",
    nota: "Disponible ÷ (tiempo − apagado − sin dato) · día de producción (igual que Paros)",
    serie: (D) => pts(par(D), (x) => disponible(x) >= MIN_DISPONIBLE, (x) => x.disponibilidad) },
  { k: "falla", t: "Minutos en falla", u: "min", d: 1, mal: "sube", sec: "paros",
    nota: "Falla del conveyor (CVY_FAULT) · día de producción (igual que Paros)",
    serie: (D) => pts(par(D), (x) => disponible(x) >= MIN_DISPONIBLE, (x) => x.min_falla) },
  { k: "fallas", t: "Fallas por día", u: "", d: 0, mal: "sube", sec: "paros",
    nota: "Fallas que empiezan ese día, sin microparos · con pocas fallas por día el ruido es grande",
    serie: (D) => pts(par(D), (x) => disponible(x) >= MIN_DISPONIBLE, (x) => x.fallas) },
  { k: "horno", t: "Motor 4 (horno) parado", u: "min", d: 1, mal: "sube", sec: "paros",
    nota: "STOP_OVEN · se cuenta aparte, no cambia la disponibilidad (igual que Paros)",
    serie: (D) => pts(par(D), (x) => disponible(x) >= MIN_DISPONIBLE, (x) => x.min_horno) },
];
function motores(D) {
  const M = D.motores; if (!M) return [];
  const nombre = (c) => String(c).replace(/^Corriente_/, "").replace(/_/g, " ");
  return (M.motores || []).map((m) => ({
    k: "m" + m.tag, t: nombre(m.codigo), u: "A", d: 2, mal: "sube", bienOpuesto: false, sec: "motores", motor: m,
    nota: `Corriente promedio en marcha · día de producción${m.fase ? " · umbrales: " + m.fase : ""}`,
    serie: (D2) => (D2.motores?.dias || []).filter((x) => x.tag === m.tag && +x.horas >= MIN_HORAS_MOTOR && esNum(x.prom))
                                          .map((x) => ({ dia: x.dia, v: +x.prom })),
  }));
}

// ===================== bitácora de cambios a los motores =====================
// Un cambio que "reinicia" (cadena nueva, baleros, lubricación…) hace que la recta de ese motor empiece
// el día de producción SIGUIENTE al cambio: lo de antes se ve en gris y no cuenta.
const diaProd = (fecha) => { const f = new Date(fecha); f.setHours(f.getHours() - 7); return iso(f); };
const aplica = (c, codigo) => !c.anulado && (c.motores.includes("*") || c.motores.includes(codigo));
function cambiosDe(codigo) { return (st.bit?.cambios || []).filter((c) => aplica(c, codigo)); }
const promedio = (xs) => (xs.length ? xs.reduce((a, b) => a + b, 0) / xs.length : null);
/** Corriente antes y después de un cambio: promedio de hasta 5 días antes (incluye el día del cambio) y 5 después. */
function antesDespues(serie, c) {
  const dc = diaProd(c.fecha);
  const a = serie.filter((p) => p.dia <= dc).slice(-5).map((p) => p.v), d = serie.filter((p) => p.dia > dc).slice(0, 5).map((p) => p.v);
  return a.length >= 2 && d.length >= 2 ? { antes: promedio(a), despues: promedio(d) } : null;
}
/** Tendencia de un motor: después de su último cambio que reinicia y sin los días fuera de ±3 ruidos. */
function analizarMotor(def) {
  const todos = def.serie(st.datos);
  const ultDia = todos.length ? todos[todos.length - 1].dia : null;
  const cambio = cambiosDe(def.motor.codigo).filter((c) => c.reinicia && (!ultDia || diaProd(c.fecha) < ultDia))
                                             .sort((a, b) => (a.fecha < b.fecha ? 1 : -1))[0] || null;
  const dc = cambio ? diaProd(cambio.fecha) : null;
  const antes = cambio ? todos.filter((p) => p.dia <= dc) : [];
  const post = cambio ? todos.filter((p) => p.dia > dc) : todos;
  const tr0 = tendencia(post);
  let tr = tr0, fueraRecta = [];
  if (tr0.ajuste && tr0.n >= 7 && tr0.sigma > 0) {
    const malos = tr0.puntos.map((p, i) => (Math.abs(p.v - tr0.ajuste[i]) > 3 * tr0.sigma ? i : -1)).filter((i) => i >= 0);
    if (malos.length && tr0.n - malos.length >= 7) {
      fueraRecta = malos.map((i) => tr0.puntos[i]);
      tr = tendencia(tr0.puntos.filter((_, i) => !malos.includes(i)));
      tr.fuera = tr0.fuera;   // el aviso del último día se conserva
    }
  }
  tr.antes = antes; tr.cambio = cambio; tr.fueraRecta = fueraRecta;
  tr.recien = !!cambio && tr.n < 7;
  tr.salto = cambio ? antesDespues(todos, cambio) : null;
  return tr;
}
function juicioDe(tr, def) {
  return tr.recien ? { c: "", z: "z-arr", ic: "🔧", tx: "Recién intervenido" } : juicio(tr, def);
}

// ===================== predicción de los motores (con la MISMA recta y el mismo ruido) =====================
const HORIZONTE = 365;   // más allá: "más de 1 año"
/**
 * En cuántos días llega la tendencia de un motor a su umbral amarillo y rojo (si sube de verdad) o al
 * bajo (si baja de verdad). La recta se hizo con los días CON DATOS (días de trabajo): lo que falta se
 * pasa a días de calendario con los días que trabajó la línea en el periodo (calendario ÷ días con datos).
 *   días = (umbral − tendencia del último día) ÷ pendiente.  Rango: pendiente ± 2 errores.
 */
function pronostico(tr, mo) {
  if (!tr.ajuste || tr.estado === "pocos" || tr.recien) return null;
  const pts = tr.puntos, ult = pts[tr.n - 1].dia;
  const span = (aFecha(ult) - aFecha(pts[0].dia)) / 864e5;
  const k = tr.n > 1 && span > 0 ? span / (tr.n - 1) : 1;            // días de calendario por día con datos
  const fin = tr.final;
  const llega = (umbral, sube) => {
    if (!esNum(umbral)) return null;
    if (sube ? fin >= umbral : fin <= umbral) return { ya: true };
    if (tr.estado !== (sube ? "alza" : "baja")) return { nunca: true };
    const falta = Math.abs(umbral - fin), m = Math.abs(tr.m);
    const cal = (pend) => (pend > 0 ? (falta / pend) * k : null);
    const d = cal(m), pronto = cal(m + 2 * tr.ee), tarde = cal(m - 2 * tr.ee);
    if (d > HORIZONTE) return { masDeUnAnio: true, pronto: pronto != null && pronto < HORIZONTE ? Math.round(pronto) : null };
    return { dias: d, fecha: sumarDias(ult, Math.ceil(d)), pronto: Math.round(pronto),
             tarde: tarde != null && tarde <= HORIZONTE ? Math.round(tarde) : null, slots: falta / m };
  };
  return { k, ult, amarillo: llega(mo.amarillo, true), rojo: llega(mo.rojo, true), bajo: llega(mo.bajo, false) };
}
const diasDe = (u) => (!u ? Infinity : u.ya ? 0 : u.dias ?? Infinity);
function urgencia(pr) { return pr ? Math.min(diasDe(pr.rojo) * 0.999, diasDe(pr.amarillo) + 0.5, diasDe(pr.bajo) * 0.999) : Infinity; }
function zonaDias(d, grave) { if (d === 0) return grave ? "peligro" : "obs"; if (d <= 30) return "peligro"; if (d <= 90) return "obs"; return "normal"; }
function fCorta(s) { const f = aFecha(s), y = f.getFullYear() !== new Date().getFullYear();
  return f.toLocaleDateString(LOC, { day: "numeric", month: "short", ...(y ? { year: "numeric" } : {}) }).replace(".", ""); }
function textoLlega(u, nombre) {
  if (!u) return "";
  if (u.ya) return `ya está en ${nombre}`;
  if (u.nunca) return "";
  if (u.masDeUnAnio) return `${nombre} en más de 1 año`;
  return `${nombre} en ~${Math.round(u.dias)} días (${fCorta(u.fecha)})`;
}

// ===================== estado de las dos pestañas =====================
// tp = Tendencias de producción (grupo Producción) · tm = Tendencias de mantenimiento (Mantenimiento > Phoenix).
// Las dos usan los mismos datos (una sola consulta) y los mismos días.
const st = {
  dias: [15, 30, 60, 90].includes(+leer("dias")) ? +leer("dias") : 30,
  hasta: null, datos: null, cargadoEl: 0, clave: "", cargando: false,
  rango: leer("rango") === "1", desde: null,   // rango = escoger desde y hasta (si no: los últimos N días hasta "hasta")
};
const MAX_DIAS = 92, MIN_DIAS = 3;             // lo que acepta /api/tendencias; con menos de 3 días no hay recta
function diasEntre(a, b) { return Math.round((aFecha(b) - aFecha(a)) / 864e5) + 1; }
/** Periodo a analizar: { desde, hasta, n } o { error } si el rango no sirve. */
function periodo() {
  const hasta = st.hasta || ayer();
  if (!st.rango) return { desde: sumarDias(hasta, -(st.dias - 1)), hasta, n: st.dias };
  const desde = st.desde || sumarDias(hasta, -(st.dias - 1)), n = diasEntre(desde, hasta);
  if (n < 1) return { error: "«Desde» debe ser antes de «Hasta»." };
  if (n < MIN_DIAS) return { error: `Escoge al menos ${MIN_DIAS} días para calcular la tendencia.` };
  if (n > MAX_DIAS) return { error: `El rango es de ${n} días: el máximo es ${MAX_DIAS}.` };
  return { desde, hasta, n };
}
const V = { tp: { sel: null, defs: {}, trs: {} }, tm: { sel: null, defs: {}, trs: {}, prs: {} } };
const graf = {};

function ayer() { const f = new Date(); f.setDate(f.getDate() - 1); return iso(f); }
function texto(def, v) {
  if (!esNum(v)) return "–";
  if (def.dinero) return new Intl.NumberFormat(LOC, { style: "currency", currency: "MXN", minimumFractionDigits: 2 }).format(v);
  return num(v, def.d);
}
function unidad(def) { return def.dinero ? "" : def.u; }
function porDia(def, tr) {   // texto de la pendiente: "+1.5 min/día", "+0.25 $/día"
  let d = def.d === 0 ? 1 : def.d;
  while (d < 4 && Math.abs(tr.m) > 0 && Math.abs(tr.m) < 5 * 10 ** -d) d++;   // que no salga "+0.00" si sí cambia
  if (def.dinero) return `${signo(tr.m, d)} $/día`;
  return `${signo(tr.m, d)}${def.u ? " " + def.u : ""}/día`;
}
const sxr = (tr) => (Number.isFinite(tr.t) ? num(Math.abs(tr.t), 1) + "×" : "∞");

// ===================== gráficas (Chart.js) =====================
// Motores: la recta se alarga hacia adelante (días de trabajo, con su fecha estimada) hasta pasar el umbral.
const capaPred = {
  id: "capaPred",
  afterDatasetsDraw(c, _, o) {
    if (!o || (!o.activo && !o.marcas?.length)) return;
    const { ctx, chartArea: a, scales: { x, y } } = c; ctx.save(); ctx.font = "600 11px Segoe UI, system-ui, sans-serif";
    const px = (i) => { const i0 = Math.floor(i), f = i - i0; const p0 = x.getPixelForValue(i0); return f ? p0 + f * (x.getPixelForValue(i0 + 1) - p0) : p0; };
    (o.marcas || []).forEach(([i, txt], k) => {   // cambios de la bitácora
      const mx = px(i); if (mx < a.left || mx > a.right) return;
      ctx.strokeStyle = o.cambio; ctx.lineWidth = 1.5; ctx.setLineDash([4, 3]);
      ctx.beginPath(); ctx.moveTo(mx, a.top); ctx.lineTo(mx, a.bottom); ctx.stroke(); ctx.setLineDash([]);
      const w = ctx.measureText(txt).width + 10, bx = mx + w + 8 > a.right ? mx - w - 4 : mx + 4, by = a.top + 18 + (k % 3) * 22;
      ctx.globalAlpha = 0.92; ctx.fillStyle = o.fondo; ctx.fillRect(bx, by, w, 18); ctx.globalAlpha = 1;
      ctx.strokeStyle = o.cambio; ctx.lineWidth = 1; ctx.strokeRect(bx + 0.5, by + 0.5, w - 1, 17);
      ctx.fillStyle = o.texto; ctx.fillText(txt, bx + 5, by + 13);
    });
    if (!o.activo) { ctx.restore(); return; }
    const xh = px(o.hoy);
    ctx.strokeStyle = o.gris; ctx.lineWidth = 1; ctx.setLineDash([]);
    ctx.beginPath(); ctx.moveTo(xh, a.top); ctx.lineTo(xh, a.bottom); ctx.stroke();
    ctx.fillStyle = o.gris; ctx.fillText("último día", xh + 4, a.top + 12);
    for (const [i, v, col, txt] of o.cruces) {
      const cx = px(i), cy = y.getPixelForValue(v); if (cx < a.left || cx > a.right) continue;
      ctx.strokeStyle = col; ctx.lineWidth = 1; ctx.setLineDash([2, 3]);
      ctx.beginPath(); ctx.moveTo(cx, cy); ctx.lineTo(cx, a.bottom); ctx.stroke(); ctx.setLineDash([]);
      ctx.fillStyle = o.fondo; ctx.lineWidth = 2.5; ctx.beginPath(); ctx.arc(cx, cy, 6, 0, 2 * Math.PI); ctx.fill(); ctx.stroke();
      const w = ctx.measureText(txt).width + 12, izq = cx + w + 10 > a.right;
      const bx = izq ? cx - w - 10 : cx + 10, by = cy + 10 + 20 > a.bottom ? cy - 30 : cy + 10;
      ctx.globalAlpha = 0.92; ctx.fillStyle = o.fondo; ctx.fillRect(bx, by, w, 20); ctx.globalAlpha = 1;
      ctx.strokeStyle = col; ctx.lineWidth = 1; ctx.strokeRect(bx + 0.5, by + 0.5, w - 1, 19);
      ctx.fillStyle = o.texto; ctx.fillText(txt, bx + 6, by + 14);
    }
    ctx.restore();
  },
};

function dibujar(id, def, tr, mini, pr, extra) {
  graf[id]?.destroy();
  const lienzo = $(id); if (!lienzo || (!tr.n && !extra?.antes?.length)) return;
  let etiquetas = tr.puntos.map((p) => diaCorto(p.dia));
  let valores = tr.puntos.map((p) => p.v);
  let ajuste = tr.ajuste ? [...tr.ajuste] : null, futuro = null, cruces = [];
  // Proyección (solo motores, en el detalle, si la tendencia es real)
  if (!mini && pr && tr.ajuste && (tr.estado === "alza" || tr.estado === "baja")) {
    const u = tr.estado === "alza" ? [pr.rojo, pr.amarillo] : [pr.bajo];
    const objetivo = Math.max(...u.map((x) => (x && x.slots ? x.slots : 0)));
    const extra = Math.min(Math.round(HORIZONTE / pr.k), Math.max(14, Math.ceil(objetivo * 1.15)));
    futuro = new Array(tr.n - 1).fill(null).concat([tr.final]);
    for (let j = 1; j <= extra; j++) {
      etiquetas.push(diaCorto(sumarDias(pr.ult, Math.round(j * pr.k))));
      valores.push(null); ajuste.push(null); futuro.push(tr.b + tr.m * (tr.n - 1 + j));
    }
    const col = (n) => css(n === "bajo" || n === "rojo" ? "--te-rojo" : "--te-amar");
    for (const [n, uu, v] of [["amarillo", pr.amarillo, def.motor.amarillo], ["rojo", pr.rojo, def.motor.rojo], ["bajo", pr.bajo, def.motor.bajo]])
      if (uu && uu.slots != null && esNum(v)) cruces.push([tr.n - 1 + uu.slots, +v, col(n), `${n} ≈ ${fCorta(uu.fecha)} (${Math.round(uu.dias)} días)`]);
  }
  // Días antes del último cambio que reinicia: van primero, en gris, y no cuentan para la recta.
  const P = extra?.antes?.length || 0, nulos = (k) => new Array(k).fill(null);
  let previos = null, marcas = [];
  if (P) {
    etiquetas = extra.antes.map((p) => diaCorto(p.dia)).concat(etiquetas);
    previos = extra.antes.map((p) => p.v).concat(nulos(valores.length));
    valores = nulos(P).concat(valores);
    if (ajuste) ajuste = nulos(P).concat(ajuste);
    if (futuro) futuro = nulos(P).concat(futuro);
    cruces = cruces.map(([i, ...r]) => [i + P, ...r]);
  }
  if (extra?.cambios?.length) {   // dónde cae cada cambio de la bitácora (entre el último día antes y el primero después)
    const dias = (extra.antes || []).map((p) => p.dia).concat(tr.puntos.map((p) => p.dia));
    for (const c of extra.cambios) {
      const dc = diaProd(c.fecha), i = dias.findIndex((d) => d > dc);
      if (i > 0) marcas.push([i - 0.5, `🔧 ${c.tipo}${c.reinicia ? "" : " (no reinicia)"}`]);
    }
  }
  const serie = css("--serie-1"), tend = css("--te-tend"), banda = css("--te-banda"), sup = css("--superficie");
  const texto2 = css("--texto-2"), rejilla = css("--rejilla"), txt = css("--texto");
  const centro = ajuste ? ajuste.map((a, i) => (a ?? futuro?.[i] ?? null)) : null;
  const ds = [];
  if (centro) {
    ds.push({ label: "ruido+", data: centro.map((a) => (a == null ? null : a + tr.sigma)), borderWidth: 0, pointRadius: 0, fill: false, order: 5 });
    ds.push({ label: "Ruido (±1 desviación)", data: centro.map((a) => (a == null ? null : a - tr.sigma)), borderWidth: 0, pointRadius: 0,
              fill: "-1", backgroundColor: banda, order: 5 });
    ds.push({ label: "Tendencia", data: ajuste, borderColor: tend, borderWidth: mini ? 1.5 : 2, borderDash: [6, 4],
              pointRadius: 0, fill: false, order: 2 });
  }
  if (futuro) ds.push({ label: "Predicción", data: futuro, borderColor: css("--te-pred"), borderWidth: 2.5, borderDash: [7, 5],
                        pointRadius: 0, fill: false, order: 2 });
  if (!mini && def.motor) {
    for (const [k, v, c] of [["Umbral amarillo", def.motor.amarillo, "--te-amar"], ["Umbral rojo", def.motor.rojo, "--te-rojo"],
                              ...(pr?.bajo && !pr.bajo.nunca ? [["Umbral bajo", def.motor.bajo, "--te-rojo"]] : [])])
      if (esNum(v)) ds.push({ label: k, data: etiquetas.map(() => +v), borderColor: css(c), borderWidth: 1.5, borderDash: [4, 3],
                              pointRadius: 0, fill: false, order: 3 });
  }
  if (previos && extra?.trAntes?.ajuste) {   // «Desde un cambio»: la recta de los días de antes, para comparar
    const pos = Object.fromEntries(extra.trAntes.puntos.map((q, i) => [q.dia, i]));
    const rA = extra.antes.map((q) => (q.dia in pos ? extra.trAntes.ajuste[pos[q.dia]] : null)).concat(nulos(valores.length - P));
    ds.push({ label: "Tendencia de antes", data: rA, borderColor: css("--te-antes"), borderWidth: 1.8, borderDash: [5, 4], pointRadius: 0, fill: false, order: 2, spanGaps: true });
  }
  if (previos) ds.push({ label: "Antes del cambio", data: previos, borderColor: css("--te-antes"), backgroundColor: css("--te-antes"),
                         borderWidth: 1.5, pointRadius: 3, pointBorderColor: sup, pointBorderWidth: 1, tension: 0, fill: false, order: 1, spanGaps: false });
  ds.push({ label: "Valor del día", data: valores, borderColor: serie, backgroundColor: serie, borderWidth: 2,
            pointRadius: mini ? valores.map((_, i) => (i === tr.n - 1 ? 3 : 0)) : 4,
            pointHoverRadius: mini ? 3 : 6, pointBorderColor: sup, pointBorderWidth: mini ? 1 : 2, tension: 0, fill: false, order: 1, spanGaps: false });
  graf[id] = new Chart(lienzo, {
    type: "line",
    data: { labels: etiquetas, datasets: ds },
    options: {
      responsive: true, maintainAspectRatio: false, animation: false,
      interaction: { mode: "index", intersect: false },
      layout: { padding: mini ? { top: 4, bottom: 2, left: 2, right: 4 } : 0 },
      plugins: {
        legend: { display: false },
        tooltip: mini ? { enabled: false } : {
          backgroundColor: sup, titleColor: txt, bodyColor: texto2, borderColor: rejilla, borderWidth: 1, padding: 10,
          displayColors: false,
          filter: (c) => c.parsed.y != null && !c.dataset.label.startsWith("ruido+") && !c.dataset.label.startsWith("Ruido"),
          callbacks: {
            title: (it) => it[0].dataIndex >= P + tr.n ? `${it[0].label} (estimado)` : it[0].dataIndex < P ? `${it[0].label} (antes del cambio)` : it[0].label,
            label: (c) => `${c.dataset.label}: ${texto(def, c.parsed.y)}${unidad(def) ? " " + unidad(def) : ""}`,
            afterBody: (items) => {
              const i0 = items[0]?.dataIndex, i = i0 == null ? null : i0 - P; if (i == null || !tr.ajuste || i < 0 || i >= tr.n) return "";
              const dif = tr.puntos[i].v - tr.ajuste[i];
              const fuera = tr.sigma > 0 && Math.abs(dif) > 3 * tr.sigma;
              return `Diferencia con la tendencia: ${signo(dif, def.d === 0 ? 1 : def.d)}${fuera ? "  ⚠ fuera de ±3σ" : ""}`;
            },
          },
        },
        capaPred: { activo: !!futuro, hoy: P + tr.n - 1, cruces, marcas, cambio: css("--te-cambio"), gris: css("--texto-3"), fondo: sup, texto: txt },
      },
      scales: mini ? { x: { display: false }, y: { display: false, grace: "8%" } } : {
        x: { grid: { display: false }, border: { color: rejilla }, ticks: { color: texto2, maxRotation: 0, autoSkip: true, maxTicksLimit: 10 } },
        y: { grid: { color: rejilla }, border: { display: false }, grace: "8%",
             ticks: { color: texto2, maxTicksLimit: 6, callback: (v) => texto(def, v) + (def.u === "%" ? " %" : "") } },
      },
    },
    plugins: [capaPred],
  });
}

// ===================== pantalla =====================
function tarjeta(p, def, tr) {
  const j = juicioDe(tr, def), pr = V[p].prs?.[def.k];
  const ult = tr.puntos[tr.n - 1];
  const el = document.createElement("div");
  el.className = `panel te-card ${j.c}${V[p].sel === def.k ? " sel" : ""}`;
  el.tabIndex = 0; el.setAttribute("role", "button"); el.dataset.k = def.k;
  el.setAttribute("aria-label", `${def.t}: ${j.tx}. Ver detalle`);
  const lineaTend = tr.ajuste
    ? `<div class="te-linea">Tendencia <b>${porDia(def, tr)}</b> · ${texto(def, tr.inicio)} → ${texto(def, tr.final)} (${signo(tr.cambioPct, 1)} %)</div>
       <div class="te-linea">Señal ÷ ruido <b>${sxr(tr)}</b> · ruido ±${texto(def, tr.sigma)}</div>`
    : `<div class="te-linea">Hacen falta al menos 3 días con datos.</div>`;
  let lineaPred = "";
  if (pr) {
    const partes = [textoLlega(pr.amarillo, "amarillo"), textoLlega(pr.rojo, "rojo"), textoLlega(pr.bajo, "bajo")].filter(Boolean);
    const z = zonaDias(Math.min(diasDe(pr.amarillo), diasDe(pr.rojo), diasDe(pr.bajo)), diasDe(pr.rojo) === 0 || diasDe(pr.bajo) === 0);
    if (partes.length) lineaPred = `<div class="te-pred pr-${z}">${partes.join(" · ")}</div>`;
  }
  if (tr.cambio) {
    const c = tr.cambio, s = tr.salto;
    lineaPred += `<div class="te-cambio">🔧 ${esc(c.tipo)} · ${fCorta(c.fecha.slice(0, 10))} — ${tr.recien
      ? `recién intervenido: ${tr.n} de 7 días para la tendencia` : `tendencia desde ahí (${tr.n} días)`}` +
      (s ? ` · ${num(s.antes, 2)} → ${num(s.despues, 2)} A (${signo(100 * (s.despues - s.antes) / s.antes, 1)} %)` : "") + `</div>`;
  }
  if (tr.fueraRecta?.length)
    lineaPred += `<div class="te-linea">${tr.fueraRecta.length === 1 ? "1 día raro fuera de la recta" : tr.fueraRecta.length + " días raros fuera de la recta"}: ${tr.fueraRecta.map((x) => diaCorto(x.dia)).join(", ")}</div>`;
  el.innerHTML = `
    <div class="te-card-cab"><h3>${esc(def.t)}</h3><span class="z ${j.z}">${j.ic} ${esc(j.tx)}</span></div>
    <div class="te-valor">${ult ? `<b>${texto(def, ult.v)}</b><span class="u">${esc(unidad(def))}</span><span class="te-dia">${diaCorto(ult.dia)}</span>`
                                : `<span class="te-vacio">Sin días con datos en el rango</span>`}</div>
    ${tr.n ? lineaTend : ""}${lineaPred}
    ${tr.fuera ? `<span class="te-fuera">⚠ El último día salió ${tr.fuera === "alto" ? "alto" : "bajo"} (fuera de ±3σ)</span>` : ""}
    ${tr.n ? `<div class="te-spark"><canvas id="${p}-sp-${def.k}" aria-hidden="true"></canvas></div>` : ""}
    <div class="nota">${tr.n} día${tr.n === 1 ? "" : "s"} con datos</div>`;
  el.onclick = () => seleccionar(p, def.k, true);
  el.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); seleccionar(p, def.k, true); } };
  return el;
}

function pintarGrupo(p, contenedor, defs) {
  contenedor.replaceChildren();
  for (const def of defs) {
    const tr = def.motor ? analizarMotor(def) : tendencia(def.serie(st.datos));
    V[p].defs[def.k] = def; V[p].trs[def.k] = tr;
    if (def.motor) V[p].prs[def.k] = pronostico(tr, def.motor);
    contenedor.append(tarjeta(p, def, tr));
  }
  for (const def of defs) if (V[p].trs[def.k].n) dibujar(`${p}-sp-${def.k}`, def, V[p].trs[def.k], true);
}

function errorSeccion(id, mensajes) {
  const e = $(id); const m = mensajes.filter(Boolean);
  e.hidden = !m.length; e.textContent = m.join(" · ");
}

function pintar(p) {
  const D = st.datos; if (!D) return;
  V[p].defs = {}; V[p].trs = {}; if (V[p].prs) V[p].prs = {};
  const E = D.errores || {};
  for (const k of Object.keys(graf)) if (k.startsWith(p + "-")) { graf[k].destroy(); delete graf[k]; }
  let todos;
  if (p === "tp") {
    errorSeccion("tp-grid-error", [E.ciclos, E.carritos, E.paros]);
    pintarGrupo(p, $("tp-grid"), PROD.filter((d) => !E[d.sec]));
    todos = PROD;
  } else {
    errorSeccion("tm-grid-error", [E.paros, E.motores]);
    pintarGrupo(p, $("tm-grid"), MANT.filter((d) => !E[d.sec]));
    const mo = motores(D);
    $("tm-mot-cab").hidden = !mo.length;
    pintarGrupo(p, $("tm-mot-grid"), mo);
    pintarPrediccion(mo);
    pintarBitacora();
    todos = [...MANT, ...mo];
    setTimeout(() => window.Simple?.pintar(), 0);   // vista simple (simple.js): después de que se pinte todo
  }
  $(p + "-filtros-nota").hidden = !D.filtros || p !== "tp";
  $(p + "-filtros-nota").textContent = D.filtros ? `Filtros de datos activos: ${D.filtros}` : "";
  resumen(p, todos);
  const visibles = todos.map((d) => d.k).filter((k) => V[p].defs[k]);
  if (!visibles.includes(V[p].sel)) V[p].sel = visibles[0] || null;
  seleccionar(p, V[p].sel, false);
}

// Tabla de motores: en cuántos días llega cada uno, el que llega antes primero.
function celdaUmbral(u, grave, umbral) {
  if (!esNum(umbral)) return `<span class="nota">sin umbral</span>`;
  if (!u) return "–";
  if (u.ya) return `<span class="z z-${grave ? "peligro" : "obs"}">${grave ? "▲ Ya está en rojo" : "! Ya está en amarillo"}</span>`;
  if (u.nunca) return `<span class="pr-no">No se acerca</span>`;
  if (u.masDeUnAnio) return `<span class="pr-dias pr-lejos">más de 1 año</span>${u.pronto != null ? `<span class="pr-sub">quizá desde ${u.pronto} días</span>` : ""}`;
  const d = Math.round(u.dias), rango = u.tarde != null ? `entre ${u.pronto} y ${u.tarde} días` : `${u.pronto} días o más`;
  return `<span class="pr-dias pr-${zonaDias(u.dias, grave)}">${d === 0 ? "hoy" : d === 1 ? "1 día" : `${d} días`}</span>` +
         `<span class="pr-sub">≈ ${fCorta(u.fecha)} · ${rango}</span>`;
}
function pintarPrediccion(mo) {
  const caja = $("tm-pred"); caja.hidden = !mo.length; if (!mo.length) return;
  const filas = mo.map((def) => ({ def, tr: V.tm.trs[def.k], pr: V.tm.prs[def.k] }))
    .sort((a, b) => urgencia(a.pr) - urgencia(b.pr) || a.def.t.localeCompare(b.def.t, "es", { numeric: true }));
  const pronto = filas.filter((f) => f.pr && esNum(f.def.motor.amarillo) && urgencia(f.pr) <= 90);
  $("tm-pred-res").className = "pr-res" + (pronto.some((f) => urgencia(f.pr) <= 30) ? " pr-res-mal" : pronto.length ? " pr-res-obs" : "");
  $("tm-pred-res").innerHTML = pronto.length
    ? `<b>${pronto.length === 1 ? "1 motor se acerca" : pronto.length + " motores se acercan"} a un umbral en los próximos 90 días:</b> ` +
      pronto.map((f) => `${esc(f.def.t)} (${[textoLlega(f.pr.amarillo, "amarillo"), textoLlega(f.pr.rojo, "rojo"), textoLlega(f.pr.bajo, "bajo")]
        .filter(Boolean).join(", ")})`).join(" · ")
    : "Ningún motor se acerca a sus umbrales en los próximos 90 días con la tendencia actual.";
  $("tm-pred-tb").innerHTML = filas.map(({ def, tr, pr }) => {
    const m = def.motor, sel = V.tm.sel === def.k ? ' class="sel"' : "";
    const ult = tr.puntos[tr.n - 1];
    const ini = `<tr data-k="${def.k}" tabindex="0"${sel}><td><b>${esc(def.t)}</b>${esNum(m.amarillo) ? `<span class="pr-sub">amarillo ${num(m.amarillo, 2)} A · rojo ${num(m.rojo, 2)} A</span>` : ""}</td>
      <td class="num" data-l="Último día">${ult ? texto(def, ult.v) + " A" : "–"}</td>`;
    if (!pr && tr.recien) return ini + `<td colspan="4" data-l="Tendencia"><span class="pr-t pr-baja">🔧 Recién intervenido</span><span class="pr-sub">${esc(tr.cambio.tipo)} el ${fCorta(tr.cambio.fecha.slice(0, 10))}: ${tr.n} de 7 días después del cambio para volver a predecir</span></td></tr>`;
    if (!pr) return ini + `<td colspan="4" data-l="Tendencia"><span class="nota">Pocos días con el motor en marcha (${tr.n} de 7 como mínimo)</span></td></tr>`;
    const tend = tr.estado === "alza" ? `<span class="pr-t pr-sube">▲ sube</span>` : tr.estado === "baja" ? `<span class="pr-t pr-baja">▼ baja</span>` : `<span class="pr-t">— estable</span>`;
    let bajo = "";
    if (pr.bajo && !pr.bajo.nunca && esNum(m.bajo))
      bajo = pr.bajo.ya ? `<span class="z z-peligro pr-bajo">▲ Abajo del umbral bajo (${num(m.bajo, 2)} A)</span>`
           : pr.bajo.masDeUnAnio ? `<span class="pr-sub">a bajo (${num(m.bajo, 2)} A) en más de 1 año</span>`
           : `<span class="pr-bajo">a bajo (${num(m.bajo, 2)} A) en <b class="pr-${zonaDias(pr.bajo.dias, true)}">${Math.round(pr.bajo.dias)} días</b></span><span class="pr-sub">≈ ${fCorta(pr.bajo.fecha)}</span>`;
    const umb = esNum(m.amarillo)
      ? `<td data-l="A amarillo">${celdaUmbral(pr.amarillo, false, m.amarillo)}</td><td data-l="A rojo">${celdaUmbral(pr.rojo, true, m.rojo)}</td>`
      : `<td colspan="2" data-l="Umbrales"><span class="nota">Sin umbrales todavía (aprendiendo): no hay a qué llegar</span></td>`;
    return ini + `<td data-l="Tendencia">${tend}<span class="pr-sub">${porDia(def, tr)}</span>${bajo}</td>${umb}
      <td data-l="Señal ÷ ruido"><b>${sxr(tr)}</b><span class="pr-sub">${tr.estado === "plana" ? "menos de 2×: sin tendencia" : "ruido ±" + texto(def, tr.sigma) + " A"}</span></td></tr>`;
  }).join("");
  document.querySelectorAll("#tm-pred-tb tr").forEach((tr) => {
    tr.onclick = () => seleccionar("tm", tr.dataset.k, true);
    tr.onkeydown = (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); seleccionar("tm", tr.dataset.k, true); } };
  });
}

function resumen(p, defs) {
  const lista = defs.filter((d) => V[p].trs[d.k]).map((d) => ({ d, tr: V[p].trs[d.k], j: juicio(V[p].trs[d.k], d) }));
  const grupo = (f) => lista.filter(f);
  const mal = grupo((x) => x.j.c === "mal"), bien = grupo((x) => x.j.c === "bien");
  const estables = grupo((x) => x.tr.estado === "plana"), fuera = grupo((x) => x.tr.fuera);
  const caja = $(p + "-res"); caja.replaceChildren();
  const tile = (titulo, xs, borde, vacio) => {
    const t = document.createElement("div"); t.className = `tile ${borde}`;
    t.innerHTML = `<span class="t-label">${titulo}</span><span class="t-valor">${xs.length}</span><span class="t-sub"></span>`;
    const sub = t.querySelector(".t-sub");
    if (!xs.length) sub.textContent = vacio;
    xs.forEach((x, i) => {
      const b = document.createElement("button"); b.type = "button"; b.textContent = x.d.t + (i < xs.length - 1 ? "," : "");
      b.onclick = () => seleccionar(p, x.d.k, true); sub.append(b);
    });
    caja.append(t);
  };
  tile("Con tendencia en contra", mal, "borde-peligro", "Ninguno");
  tile("Mejorando", bien, "borde-normal", "Ninguno");
  tile("Estables (sin tendencia clara)", estables, "borde-sin", "Ninguno");
  tile("Último día fuera de lo normal", fuera, "borde-obs", "Ninguno: el último día de todos está dentro de ±3σ");
}

function seleccionar(p, k, desplazar) {
  const def = V[p].defs[k], tr = V[p].trs[k], pr = V[p].prs?.[k];
  document.querySelectorAll(`#tab-${p === "tp" ? "tendencias" : "tendmaq"} .te-card`).forEach((c) => c.classList.toggle("sel", c.dataset.k === k));
  if (p === "tm") document.querySelectorAll("#tm-pred-tb tr").forEach((r) => r.classList.toggle("sel", r.dataset.k === k));
  const panel = $(p + "-det");
  if (!def || !tr) { panel.hidden = true; return; }
  V[p].sel = k; panel.hidden = false;
  if (p === "tm" && def.motor) window.Picos?.motor(def.motor.codigo, false);
  const j = juicioDe(tr, def);
  $(p + "-det-tit").textContent = def.t + (def.motor ? " (corriente)" : "");
  $(p + "-det-sub").textContent = def.nota;
  $(p + "-det-estado").className = `z ${j.z}`; $(p + "-det-estado").textContent = `${j.ic} ${j.tx}`;
  let res = tr.ajuste
    ? `Tendencia ${porDia(def, tr)} · ${texto(def, tr.inicio)} → ${texto(def, tr.final)} ${unidad(def)} (${signo(tr.cambioPct, 1)} %) · ` +
      `señal ÷ ruido ${sxr(tr)} · ruido ±${texto(def, tr.sigma)} · ` +
      `promedio ${texto(def, tr.promedio)} ${unidad(def)} · ${tr.n} días con datos`
    : `${tr.n} día(s) con datos: hacen falta al menos 3 para calcular la tendencia.`;
  if (pr) {
    const partes = [textoLlega(pr.amarillo, "amarillo"), textoLlega(pr.rojo, "rojo"), textoLlega(pr.bajo, "bajo")].filter(Boolean);
    res += partes.length ? ` · Predicción: ${partes.join(" · ")}` : tr.estado === "plana" ? " · Predicción: sin tendencia clara, no se acerca a los umbrales" : "";
  }
  if (tr.cambio) res += ` · Desde el cambio del ${fCorta(tr.cambio.fecha.slice(0, 10))} (${tr.cambio.tipo})` +
    (tr.recien ? `: van ${tr.n} de 7 días para volver a calcular la tendencia` : "") +
    (tr.salto ? ` · corriente ${num(tr.salto.antes, 2)} → ${num(tr.salto.despues, 2)} A` : "");
  if (tr.fueraRecta?.length) res += ` · fuera de la recta (más de 3 ruidos): ${tr.fueraRecta.map((x) => diaCorto(x.dia)).join(", ")}`;
  $(p + "-det-res").textContent = res;
  const ley = [`<span><i class="punto" style="background:${css("--serie-1")}"></i>Valor del día</span>`];
  if (tr.ajuste) ley.push(`<span><i class="guion" style="color:${css("--te-tend")}"></i>Tendencia</span>`,
                          `<span><i class="banda" style="background:${css("--te-banda")}"></i>Ruido (±1 desviación)</span>`);
  if (pr && (tr.estado === "alza" || tr.estado === "baja")) ley.push(`<span><i class="guion" style="color:${css("--te-pred")}"></i>Predicción</span>`);
  if (tr.antes?.length) ley.push(`<span><i class="punto" style="background:${css("--te-antes")}"></i>Antes del cambio (no cuenta)</span>`);
  if (def.motor && cambiosDe(def.motor.codigo).length) ley.push(`<span><i class="guion" style="color:${css("--te-cambio")}"></i>Cambio (bitácora)</span>`);
  if (def.motor) ley.push(`<span><i class="guion" style="color:${css("--te-amar")}"></i>Umbral amarillo</span>`,
                          `<span><i class="guion" style="color:${css("--te-rojo")}"></i>Umbral rojo${pr?.bajo && !pr.bajo.nunca ? " y bajo" : ""}</span>`);
  $(p + "-det-ley").innerHTML = ley.join("");
  dibujar(p + "-det-graf", def, tr, false, pr, def.motor ? { antes: tr.antes || [], cambios: cambiosDe(def.motor.codigo) } : null);
  // tabla
  const tb = $(p + "-det-tabla").querySelector("tbody"); tb.replaceChildren();
  const filas = tr.puntos.map((pt, i) => ({ pt, a: tr.ajuste?.[i] })).reverse();
  for (const { pt, a } of filas) {
    const tr2 = document.createElement("tr");
    const dif = esNum(a) ? pt.v - a : null;
    const fuera = esNum(dif) && tr.sigma > 0 && Math.abs(dif) > 3 * tr.sigma;
    for (const [t, c] of [[diaCorto(pt.dia), ""], [texto(def, pt.v), "num"], [esNum(a) ? texto(def, a) : "–", "num"],
                          [esNum(dif) ? signo(dif, def.d === 0 ? 1 : def.d) : "–", "num"], [fuera ? "⚠ fuera de ±3σ" : "", fuera ? "alerta" : ""]]) {
      const td = document.createElement("td"); td.textContent = t; if (c) td.className = c; tr2.append(td);
    }
    tb.append(tr2);
  }
  $(p + "-det-ucol").textContent = def.dinero ? "Valor ($)" : `Valor${def.u ? " (" + def.u + ")" : ""}`;
  if (desplazar) panel.scrollIntoView({ behavior: "smooth", block: "nearest" });
}

// ===================== bitácora: tabla, registrar y anular =====================
const nombreMotor = (codigo) => (codigo === "*" ? "Toda la línea" : String(codigo).replace(/^Corriente_/, "").replace(/_/g, " "));
const listaMotores = () => (st.datos?.motores?.motores || []).map((m) => ({ codigo: m.codigo, tag: m.tag, t: nombreMotor(m.codigo) }));
function fechaHora(s) { const f = new Date(s); return `${diaCorto(iso(f))}/${f.getFullYear()} ${String(f.getHours()).padStart(2, "0")}:${String(f.getMinutes()).padStart(2, "0")}`; }
function pintarBitacora() {
  const B = st.bit || {}, err = $("bi-error");
  err.hidden = !B.error; err.textContent = B.error ? "No se pudo leer la bitácora: " + B.error : "";
  $("bi-nuevo").hidden = !B.puedeRegistrar; $("bi-solo-local").hidden = !!B.puedeRegistrar || !!B.error;
  const sel = $("bi-filtro"), antes = sel.value;
  sel.replaceChildren(new Option("Todos", ""), ...listaMotores().map((m) => new Option(m.t, m.codigo)));
  sel.value = antes;
  const cambios = (B.cambios || []).filter((c) => !sel.value || c.motores.includes("*") || c.motores.includes(sel.value));
  const series = Object.fromEntries(motores(st.datos).map((d) => [d.motor.codigo, d.serie(st.datos)]));
  $("bi-tb").innerHTML = !cambios.length
    ? `<tr><td colspan="10" class="nota">${B.cambios?.length ? "Ningún cambio para este motor." : "Todavía no hay cambios registrados."}</td></tr>`
    : cambios.map((c) => {
        const mots = c.motores.includes("*") ? ["*"] : c.motores;
        const salto = mots.includes("*") ? `<span class="nota">ver en cada motor</span>` : mots.map((m) => {
          const s = series[m] ? antesDespues(series[m], c) : null;
          return s ? `<span class="bi-salto">${mots.length > 1 ? esc(nombreMotor(m)) + ": " : ""}${num(s.antes, 2)} → <b>${num(s.despues, 2)} A</b> (${signo(100 * (s.despues - s.antes) / s.antes, 1)} %)</span>`
                   : `<span class="nota">${mots.length > 1 ? esc(nombreMotor(m)) + ": " : ""}faltan días</span>`;
        }).join("");
        return `<tr class="${c.anulado ? "bi-anulado" : ""}">
          <td data-l="Fecha">${fechaHora(c.fecha)}</td>
          <td data-l="Motor(es)">${mots.map((m) => esc(nombreMotor(m))).join(", ")}</td>
          <td data-l="Tipo"><b>${esc(c.tipo)}</b></td>
          <td data-l="Qué se hizo">${esc(c.descripcion)}${c.anulado ? `<span class="pr-sub">Anulado: ${esc(c.motivoAnulado || "")}</span>` : ""}</td>
          <td data-l="Quién">${esc(c.quien)}</td>
          <td data-l="Orden">${esc(c.orden || "–")}</td>
          <td data-l="Tendencia">${c.reinicia ? `<span class="z z-arr">↺ Reinicia</span>` : `<span class="nota">Solo anotado</span>`}</td>
          <td class="num" data-l="Antes → después">${c.anulado ? "–" : salto}</td>
          <td class="bi-efecto" data-l="Efecto" data-id="${esc(c.id)}"></td>
          <td>${B.puedeRegistrar && !c.anulado ? `<button type="button" class="btn-sec bi-anular-btn" data-id="${esc(c.id)}">Anular</button>` : ""}</td></tr>`;
      }).join("");
  document.querySelectorAll(".bi-anular-btn").forEach((b) => (b.onclick = () => abrirAnular(b.dataset.id)));
  window.Picos?.decorarBitacora();
}
async function enviar(url, cuerpo) {
  let r;
  try { r = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(cuerpo) }); }
  catch { throw new Error("No hay conexión con la página."); }
  let d = null; try { d = await r.json(); } catch { /* sin cuerpo */ }
  if (!r.ok) throw new Error(d?.error || `Error ${r.status}`);
  return d;
}
const pideClave = () => typeof config !== "undefined" && !!config.requiereClave;
// «¿Reinicia la tendencia?» ya no se propone según el tipo: siempre lo escoge quien registra.
function ajustarReinicia() {
  $("bi-rei-nota").textContent = "Tú decides. Si reinicia, la predicción usa solo los días después del cambio (necesita 7). " +
    "Reinicie o no, el cambio siempre sale en «¿El cambio tuvo efecto?».";
}
// Planeación (permiso "planmant"): el registro es una INTERVENCIÓN con uno o varios trabajos y su motivo.
const conPlan = () => typeof puede === "function" && puede("planmant");
function trabajosElegidos() { return [...$("bi-lista-tipos").querySelectorAll("input:checked")].map((x) => x.value); }
function notaTrabajos() {
  const n = trabajosElegidos().length, folio = $("bi-orden").value.trim();
  $("bi-trab-nota").textContent = n > 1 ? `Se guardan ${n} trabajos con el folio ${folio || "que ponga la página (INT-AAAA-NNN)"}: cada uno reinicia su contador de horas de marcha y el efecto se evalúa una sola vez para la intervención.` : "";
}
function abrirRegistro() {
  const f = new Date(); f.setSeconds(0, 0);
  const loc = new Date(f.getTime() - f.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
  $("bi-fecha").value = loc; $("bi-fecha").max = loc;
  $("bi-tipo").replaceChildren(...(st.bit?.grupos?.length
    ? st.bit.grupos.map((g) => { const og = document.createElement("optgroup"); og.label = g.grupo; og.append(...g.tipos.map((t) => new Option(t, t))); return og; })
    : (st.bit?.tipos || []).map((t) => new Option(t, t))));
  $("bi-lista-mot").innerHTML = listaMotores().map((m) => `<label><input type="checkbox" value="${esc(m.codigo)}"> ${esc(m.t)}</label>`).join("");
  $("bi-todos").checked = false; $("bi-desc").value = ""; $("bi-orden").value = ""; $("bi-clave").value = "";
  $("bi-clave-l").hidden = !pideClave(); $("bi-form-error").hidden = true;
  document.querySelectorAll('input[name="bi-rei"]').forEach((r) => { r.checked = false; });
  const filtro = $("bi-filtro").value;
  if (filtro) { const x = $("bi-lista-mot").querySelector(`input[value="${CSS.escape(filtro)}"]`); if (x) x.checked = true; }
  const plan = conPlan();
  $("bi-dlg-tit").textContent = plan ? "Registrar una intervención" : "Registrar un cambio a los motores";
  $("bi-dlg-nota").textContent = plan ? "Lo que tiene * es obligatorio. Una intervención = todo lo que se hizo en el mismo paro." : "Lo que tiene * es obligatorio.";
  $("bi-tipo-l").hidden = plan; $("bi-motivo").hidden = !plan; $("bi-trabajos").hidden = !plan;
  if (plan) {
    const grupos = st.bit?.grupos?.length ? st.bit.grupos : [{ grupo: "", tipos: st.bit?.tipos || [] }];
    $("bi-lista-tipos").innerHTML = grupos.map((g) => `${g.grupo ? `<div class="bi-grupo">${esc(g.grupo)}</div>` : ""}<div class="bi-tipos">${
      g.tipos.map((t) => `<label><input type="checkbox" value="${esc(t)}"> ${esc(t)}</label>`).join("")}</div>`).join("");
    $("bi-lista-tipos").querySelectorAll("input").forEach((x) => (x.onchange = notaTrabajos));
    $("bi-orden").oninput = notaTrabajos;
    document.querySelectorAll('input[name="bi-mot"]').forEach((r) => { r.checked = false; });
    notaTrabajos();
  }
  ajustarReinicia(); $("bi-dlg").showModal();
}
function abrirAnular(id) {
  const c = (st.bit?.cambios || []).find((x) => x.id === id); if (!c) return;
  $("bi-anular").dataset.id = id;
  $("bi-anular-que").textContent = `${fechaHora(c.fecha)} · ${c.tipo} · ${c.motores.map(nombreMotor).join(", ")} · ${c.descripcion}. ` +
    "El registro no se borra: queda tachado y deja de contar para la tendencia.";
  $("bi-motivo").value = ""; $("bi-clave2").value = ""; $("bi-clave2-l").hidden = !pideClave(); $("bi-anular-error").hidden = true;
  $("bi-anular").showModal();
}
function despuesDeGuardar(d) { st.bit = { ...st.bit, cambios: d.cambios }; pintar("tm"); window.Picos?.bitacora(st.bit); }
function iniciarBitacora() {
  $("bi-nuevo").onclick = abrirRegistro;
  $("bi-filtro").onchange = pintarBitacora;
  $("bi-tipo").onchange = ajustarReinicia;
  $("bi-todos").onchange = () => $("bi-lista-mot").querySelectorAll("input").forEach((x) => { x.disabled = $("bi-todos").checked; });
  $("bi-cancelar").onclick = () => $("bi-dlg").close();
  $("bi-anular-cancelar").onclick = () => $("bi-anular").close();
  $("bi-form").onsubmit = async (ev) => {
    ev.preventDefault();
    const motores = $("bi-todos").checked ? ["*"] : [...$("bi-lista-mot").querySelectorAll("input:checked")].map((x) => x.value);
    const plan = conPlan(), tipos = plan ? trabajosElegidos() : null;
    const e = $("bi-form-error"), falta = !$("bi-fecha").value ? "la fecha y hora" : !motores.length ? "el motor (o toda la línea)"
      : plan && !document.querySelector('input[name="bi-mot"]:checked') ? "escoger por qué se hizo"
      : plan && !tipos.length ? "escoger al menos un trabajo"
      : !document.querySelector('input[name="bi-rei"]:checked') ? "escoger si reinicia la tendencia"
      : $("bi-desc").value.trim().length < 3 ? "qué se hizo" : $("bi-quien").value.trim().length < 2 ? "quién lo hizo"
      : pideClave() && !$("bi-clave").value ? "la clave" : null;
    if (falta) { e.hidden = false; e.textContent = `Falta ${falta}.`; return; }
    $("bi-guardar").disabled = true;
    try {
      const d = await enviar("/api/bitacora", { fecha: $("bi-fecha").value, motores, tipo: plan ? tipos[0] : $("bi-tipo").value,
        ...(plan ? { tipos, motivo: document.querySelector('input[name="bi-mot"]:checked').value } : {}),
        reinicia: document.querySelector('input[name="bi-rei"]:checked').value === "si", descripcion: $("bi-desc").value.trim(),
        quien: $("bi-quien").value.trim(), orden: $("bi-orden").value.trim(), clave: $("bi-clave").value });
      $("bi-dlg").close(); despuesDeGuardar(d);
    } catch (x) { e.hidden = false; e.textContent = x.message; }
    finally { $("bi-guardar").disabled = false; }
  };
  $("bi-anular-form").onsubmit = async (ev) => {
    ev.preventDefault();
    const e = $("bi-anular-error");
    if ($("bi-motivo").value.trim().length < 3) { e.hidden = false; e.textContent = "Escribe por qué se anula."; return; }
    try {
      const d = await enviar("/api/bitacora/anular", { id: $("bi-anular").dataset.id, motivo: $("bi-motivo").value.trim(), clave: $("bi-clave2").value });
      $("bi-anular").close(); despuesDeGuardar(d);
    } catch (x) { e.hidden = false; e.textContent = x.message; }
  };
}

async function cargar() {
  if (st.cargando) return;
  const pe = periodo();
  for (const m of document.querySelectorAll(".te-rango-msg")) { m.hidden = !pe.error; m.textContent = pe.error || ""; }
  if (pe.error) return;                        // se queda lo que ya se veía hasta que el rango sirva
  const { desde, hasta } = pe;
  const clave = `${desde}|${hasta}`;
  st.cargando = true;
  for (const p of ["tp", "tm"]) $(p + "-datos").textContent = "Cargando…";
  try {
    const [D, B] = await Promise.all([pedir(`/api/tendencias?desde=${desde}&hasta=${hasta}`),
                                      pedir("/api/bitacora").catch((e) => ({ error: e.message }))]);
    st.datos = D; st.clave = clave; st.cargadoEl = Date.now(); st.bit = B;
    const txt = `${diaCorto(desde)} a ${diaCorto(hasta)} · ${pe.n} días${st.rango ? " (rango elegido)" : ""} · actualizado ` +
      new Date().toLocaleTimeString(LOC, { hour: "2-digit", minute: "2-digit" });
    for (const p of ["tp", "tm"]) { $(p + "-error").hidden = true; $(p + "-datos").textContent = txt; pintar(p); }
    if (!$("tab-tendmaq").hidden) window.Picos?.cargar(desde, hasta, B);   // picos.js: mismo periodo (solo en mantenimiento)
  } catch (e) {
    for (const p of ["tp", "tm"]) { $(p + "-error").hidden = false; $(p + "-error").textContent = e.message; $(p + "-datos").textContent = ""; }
  } finally { st.cargando = false; }
}

// ===================== arranque =====================
// Los días y el "hasta" son los mismos en las dos pestañas.
function marcarControles() {
  for (const b of document.querySelectorAll(".te-dias button"))
    b.classList.toggle("on", b.dataset.dias === "rango" ? st.rango : !st.rango && +b.dataset.dias === st.dias);
  const hasta = st.hasta || ayer();
  for (const h of document.querySelectorAll(".te-hasta")) h.value = hasta;
  for (const l of document.querySelectorAll(".te-desde-l")) l.hidden = !st.rango;
  for (const d of document.querySelectorAll(".te-desde")) { d.value = st.desde || sumarDias(hasta, -(st.dias - 1)); d.max = hasta; }
  if (!st.rango) for (const m of document.querySelectorAll(".te-rango-msg")) m.hidden = true;
}
function iniciar() {
  if (iniciar.hecho) return; iniciar.hecho = true;
  iniciarBitacora();
  st.hasta = ayer();
  for (const h of document.querySelectorAll(".te-hasta")) {
    h.max = iso(new Date());
    h.onchange = () => { st.hasta = h.value || ayer(); marcarControles(); cargar(); };
  }
  for (const d of document.querySelectorAll(".te-desde"))
    d.onchange = () => { if (d.value) st.desde = d.value; marcarControles(); cargar(); };
  for (const b of document.querySelectorAll(".te-dias button"))
    b.onclick = () => {
      if (b.dataset.dias === "rango") {        // empieza con el periodo que se estaba viendo
        if (!st.rango) st.desde = sumarDias(st.hasta || ayer(), -(st.dias - 1));
        st.rango = true;
      } else { st.rango = false; st.dias = +b.dataset.dias; guardar("dias", st.dias); }
      guardar("rango", st.rango ? "1" : "0"); marcarControles(); cargar();
    };
  marcarControles();
  window.matchMedia("(prefers-color-scheme: dark)").addEventListener("change", () => { if (st.datos) { pintar("tp"); pintar("tm"); } });
  setInterval(() => {   // cada 10 min, si alguna de las dos se ve (los datos cambian por día)
    if (!document.hidden && (!$("tab-tendencias").hidden || !$("tab-tendmaq").hidden)) cargar();
  }, 600_000);
}

// Para el reporte de mantenimiento (reportes.js): los MISMOS cálculos de esta pestaña, con los datos que se le pasen.
window.TendCalc = {
  tendencia, pronostico, diaProd, motores, MIN_HORAS_MOTOR,
  /** Tendencia de un motor (después de su último cambio que reinicia, sin días fuera de ±3 ruidos), con D = /api/tendencias y bit = /api/bitacora. */
  analizar(def, D, bit) {
    const a = st.datos, b = st.bit; st.datos = D; st.bit = bit;
    try { return analizarMotor(def); } finally { st.datos = a; st.bit = b; }
  },
};

// ===================== «Desde un cambio» (vista simple): solo para analizar, no cambia la predicción oficial =====================
/** Misma limpieza que analizarMotor: sin los días a más de 3 ruidos de la recta (si quedan 7 o más). */
function sinRaros(pts) {
  const tr0 = tendencia(pts);
  if (tr0.ajuste && tr0.n >= 7 && tr0.sigma > 0) {
    const malos = tr0.puntos.map((p, i) => (Math.abs(p.v - tr0.ajuste[i]) > 3 * tr0.sigma ? i : -1)).filter((i) => i >= 0);
    if (malos.length && tr0.n - malos.length >= 7) {
      const tr = tendencia(tr0.puntos.filter((_, i) => !malos.includes(i)));
      tr.fueraRecta = malos.map((i) => tr0.puntos[i]); tr.fuera = tr0.fuera; return tr;
    }
  }
  tr0.fueraRecta = []; return tr0;
}
/**
 * Tendencia de un motor contada desde un cambio de la bitácora (reinicie o no): los días después del cambio y hasta
 * el siguiente cambio de ese motor (o el último día). «Antes» = desde el cambio anterior (o el inicio) hasta el día del cambio.
 */
function analizarDesde(def, c, D = st.datos, bit = st.bit) {
  const a0 = st.datos, b0 = st.bit; st.datos = D; st.bit = bit;
  try {
    const todos = def.serie(D), dc = diaProd(c.fecha);
    const otros = cambiosDe(def.motor.codigo).filter((x) => x.id !== c.id).map((x) => diaProd(x.fecha));
    const previo = otros.filter((d) => d < dc).sort().pop() || "0000";
    const sig = otros.filter((d) => d > dc).sort()[0] || null;
    const ptsA = todos.filter((p) => p.dia > previo && p.dia <= dc);
    const ptsD = todos.filter((p) => p.dia > dc && (!sig || p.dia <= sig));
    const trD = sinRaros(ptsD), trA = sinRaros(ptsA);
    trD.antes = todos.filter((p) => p.dia <= dc); trD.cambio = c; trD.recien = trD.n < 7; trD.siguiente = sig;
    const prD = sig || trD.recien ? null : pronostico(trD, def.motor);
    const prA = trA.n >= 7 ? pronostico(trA, def.motor) : null;
    return { trD, trA, prD, prA, sig, previo, dc, ultimo: todos.length ? todos[todos.length - 1].dia : null };
  } finally { st.datos = a0; st.bit = b0; }
}
/** Dibuja en la gráfica del detalle la tendencia desde un cambio (después de seleccionar el motor). */
function dibujarDesde(k, c) {
  const def = V.tm.defs[k]; if (!def?.motor || !c) return null;
  const R = analizarDesde(def, c);
  dibujar("tm-det-graf", def, R.trD, false, R.prD, { antes: R.trD.antes, cambios: cambiosDe(def.motor.codigo), trAntes: R.trA });
  const ley = [`<span><i class="punto" style="background:${css("--te-antes")}"></i>Antes del cambio</span>`,
    `<span><i class="guion" style="color:${css("--te-antes")}"></i>Tendencia de antes</span>`,
    `<span><i class="punto" style="background:${css("--serie-1")}"></i>Desde el cambio</span>`,
    `<span><i class="guion" style="color:${css("--te-tend")}"></i>Tendencia desde el cambio</span>`];
  if (R.prD && (R.trD.estado === "alza" || R.trD.estado === "baja")) ley.push(`<span><i class="guion" style="color:${css("--te-pred")}"></i>Predicción desde el cambio</span>`);
  ley.push(`<span><i class="guion" style="color:${css("--te-amar")}"></i>Umbral amarillo</span>`, `<span><i class="guion" style="color:${css("--te-rojo")}"></i>Umbral rojo</span>`);
  $("tm-det-ley").innerHTML = ley.join("");
  $("tm-det-tit").textContent = `${def.t} (corriente) · desde el cambio del ${fCorta(R.dc)}`;
  return R;
}

/** Para la vista simple (simple.js): el estado y los cálculos de esta pestaña, sin copiarlos. */
window.TendVista = {
  get V() { return V.tm; }, get datos() { return st.datos; }, get bit() { return st.bit; }, get periodo() { return periodo(); },
  MANT, HORIZONTE, seleccionar: (k, d) => seleccionar("tm", k, d), dibujarDesde, analizarDesde, cambiosDe, diaProd,
  juicioDe, urgencia, diasDe, fCorta, porDia, texto, sxr, num, signo, esc, diaCorto, fechaHora, nombreMotor, antesDespues,
  abrirRegistro: () => abrirRegistro(),
};
window.TendCalc.analizarDesde = analizarDesde;

window.mostrarTendencias = (p) => {
  iniciar();
  const pe = periodo();
  const viejo = Date.now() - st.cargadoEl > 600_000 || (!pe.error && st.clave !== `${pe.desde}|${pe.hasta}`);
  if (!st.datos || viejo) cargar();
  else {
    for (const [k, g] of Object.entries(graf)) if (k.startsWith((p || "tp") + "-")) g.resize();
    if (p === "tm" && !pe.error) window.Picos?.cargar(pe.desde, pe.hasta, st.bit);
  }
};
})();
