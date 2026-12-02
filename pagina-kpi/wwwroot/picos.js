/* Mantenimiento > Phoenix > Tendencias: PICOS Y VARIABILIDAD de cada motor y «¿EL CAMBIO TUVO EFECTO?».
   Pide /api/motores/picos (un renglón por motor y día de producción, calculado de las lecturas de cada
   segundo) y aquí calcula la tendencia de la variabilidad, los eventos y el antes / después de cada cambio
   de la bitácora. tendencias.js le avisa cuándo cargar (mismo periodo), qué motor se escogió y la bitácora.
   window.PicosCalc tiene los cálculos para el reporte (reportes.js). No cambia nada de lo que ya había.
   Para tendencias, además del pico más alto del día: pico típico en marcha (P99), picos por hora en marcha,
   pico típico de arranque (mediana de los arranques del día) y arranques fuertes (los calcula Picos.cs). */
(() => {
"use strict";

const $ = (id) => document.getElementById(id);
const css = (n) => getComputedStyle(document.documentElement).getPropertyValue(n).trim();
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const LOC = "es-MX", nfs = {};
const esNum = (v) => v !== null && v !== undefined && v !== "" && !isNaN(v);
const num = (v, d = 1) => (esNum(v) ? (nfs[d] ??= new Intl.NumberFormat(LOC, { minimumFractionDigits: d, maximumFractionDigits: d })).format(v) : "–");
const sg = (v, d = 1) => (esNum(v) ? (v > 0 ? "+" : v < 0 ? "−" : "±") + num(Math.abs(v), d) : "–");
const pTxt = (p) => (!esNum(p) ? "–" : p < 0.001 ? "p < 0.001" : "p = " + num(p, 3));
const DIAS = ["dom", "lun", "mar", "mié", "jue", "vie", "sáb"];
const aFecha = (s) => { const [y, m, d] = s.slice(0, 10).split("-").map(Number); return new Date(y, m - 1, d); };
const iso = (f) => `${f.getFullYear()}-${String(f.getMonth() + 1).padStart(2, "0")}-${String(f.getDate()).padStart(2, "0")}`;
const diaCorto = (s) => { const f = aFecha(s); return `${DIAS[f.getDay()]} ${String(f.getDate()).padStart(2, "0")}/${String(f.getMonth() + 1).padStart(2, "0")}`; };
const dc = (s) => s.slice(8, 10) + "/" + s.slice(5, 7);
const diaProd = (fecha) => { const f = new Date(fecha); f.setHours(f.getHours() - 7); return iso(f); };
const alfa = (hex, a) => { const m = /^#?([0-9a-f]{6})$/i.exec(String(hex).trim()); if (!m) return hex; const n = parseInt(m[1], 16);
  return `rgba(${n >> 16}, ${(n >> 8) & 255}, ${n & 255}, ${a})`; };
const nombreMotor = (c) => (c === "*" ? "Toda la línea" : String(c).replace(/^Corriente_/, "").replace(/_/g, " "));
const MIN_HORAS = 3;                       // igual que la tendencia de la corriente
const EV_PICO = 1.4, EV_ARR = 1.8;         // evento: pico en marcha ≥ 1.4 × el promedio del día, arranque ≥ 1.8 ×
const VENTANA = 14, MIN_DESPUES = 7;       // efecto de un cambio: hasta 14 días de cada lado; se concluye con 7 o más después

// ===================== estadística =====================
function lgamma(x) { const c = [76.18009172947146, -86.50532032941677, 24.01409824083091, -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5];
  let y = x, t = x + 5.5; t -= (x + 0.5) * Math.log(t); let s = 1.000000000190015; for (const ci of c) s += ci / ++y; return -t + Math.log(2.5066282746310005 * s / x); }
function betacf(a, b, x) { const qab = a + b, qap = a + 1, qam = a - 1; let c = 1, d = 1 - qab * x / qap; if (Math.abs(d) < 1e-30) d = 1e-30; d = 1 / d; let h = d;
  for (let m = 1; m <= 200; m++) { const m2 = 2 * m; let aa = m * (b - m) * x / ((qam + m2) * (a + m2)); d = 1 + aa * d; if (Math.abs(d) < 1e-30) d = 1e-30; c = 1 + aa / c; if (Math.abs(c) < 1e-30) c = 1e-30; d = 1 / d; h *= d * c;
    aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2)); d = 1 + aa * d; if (Math.abs(d) < 1e-30) d = 1e-30; c = 1 + aa / c; if (Math.abs(c) < 1e-30) c = 1e-30; d = 1 / d; const del = d * c; h *= del; if (Math.abs(del - 1) < 3e-7) break; }
  return h; }
function ibeta(a, b, x) { if (x <= 0) return 0; if (x >= 1) return 1; const bt = Math.exp(lgamma(a + b) - lgamma(a) - lgamma(b) + a * Math.log(x) + b * Math.log(1 - x));
  return x < (a + 1) / (a + b + 2) ? bt * betacf(a, b, x) / a : 1 - bt * betacf(b, a, 1 - x) / b; }
/** p de dos colas de una t de Student con df grados de libertad. */
const pT = (t, df) => (!Number.isFinite(t) ? 0 : df > 0 ? ibeta(df / 2, 0.5, df / (df + t * t)) : NaN);
const media = (v) => v.reduce((s, x) => s + x, 0) / v.length;
const varianza = (v, m = media(v)) => (v.length > 1 ? v.reduce((s, x) => s + (x - m) ** 2, 0) / (v.length - 1) : NaN);
/** Prueba de Welch (antes contra después, varianzas distintas). */
function welch(a, b) {
  const ma = media(a), mb = media(b), va = varianza(a, ma) / a.length, vb = varianza(b, mb) / b.length, se = Math.sqrt(va + vb);
  const df = (va + vb) ** 2 / (va * va / (a.length - 1) + vb * vb / (b.length - 1));
  const t = se > 0 ? (mb - ma) / se : (mb === ma ? 0 : Infinity);
  return { ma, mb, d: mb - ma, t, df, p: a.length >= 2 && b.length >= 2 ? pT(Math.abs(t), df) : NaN };
}
function invertir(M) { const k = M.length, A = M.map((r, i) => [...r, ...Array.from({ length: k }, (_, j) => +(i === j))]);
  for (let i = 0; i < k; i++) { let p = i; for (let r = i + 1; r < k; r++) if (Math.abs(A[r][i]) > Math.abs(A[p][i])) p = r; [A[i], A[p]] = [A[p], A[i]];
    const d = A[i][i]; if (Math.abs(d) < 1e-12) return null; for (let j = 0; j < 2 * k; j++) A[i][j] /= d;
    for (let r = 0; r < k; r++) if (r !== i) { const f = A[r][i]; for (let j = 0; j < 2 * k; j++) A[r][j] -= f * A[i][j]; } }
  return A.map((r) => r.slice(k)); }
/** Serie de tiempo interrumpida: y = b0 + b1·(t−t0) + b2·D [+ b3·(t−t0)·D]. Regresa el salto b2 con su error y su p. */
function its(xs, ys, t0) {
  const nd = xs.filter((x) => x > t0).length, pend = nd >= 5;
  const X = xs.map((x) => { const D = x > t0 ? 1 : 0; return pend ? [1, x - t0, D, (x - t0) * D] : [1, x - t0, D]; });
  const k = X[0].length, n = ys.length, df = n - k;
  if (df < 1) return { salto: NaN, ee: NaN, p: NaN, pend, df };
  const XtX = Array.from({ length: k }, (_, a) => Array.from({ length: k }, (_, c) => X.reduce((s, r) => s + r[a] * r[c], 0)));
  const Xty = Array.from({ length: k }, (_, a) => X.reduce((s, r, i) => s + r[a] * ys[i], 0));
  const I = invertir(XtX); if (!I) return { salto: NaN, ee: NaN, p: NaN, pend, df };
  const b = I.map((r) => r.reduce((s, v, j) => s + v * Xty[j], 0));
  const e = ys.map((y, i) => y - X[i].reduce((s, v, j) => s + v * b[j], 0)), s2 = e.reduce((s, v) => s + v * v, 0) / df;
  const ee = Math.sqrt(I[2][2] * s2), t = ee > 0 ? b[2] / ee : Infinity;
  const ee3 = pend ? Math.sqrt(I[3][3] * s2) : NaN, t3 = pend ? (ee3 > 0 ? b[3] / ee3 : Infinity) : NaN;
  return { salto: b[2], ee, p: pT(Math.abs(t), df), pend, df, pendiente: b[1], cambioPend: pend ? b[3] : null,
           pCambio: pend ? pT(Math.abs(t3), df) : null };
}
/** Resultado combinado: el salto (sin la tendencia) y la diferencia de promedios tienen que coincidir. */
function veredicto(w, s, nA, nD) {
  if (nA < 3 || nD < 2) return { c: "faltan", t: "Faltan días" };
  const dir = w.d < 0 ? "bajó" : "subió";
  if (nD < MIN_DESPUES) return { c: "pre", t: (s.p < 0.05 || w.p < 0.05) ? `Preliminar · ${dir}` : "Preliminar" };
  if (s.p < 0.05 && Math.sign(s.salto) === Math.sign(w.d)) return { c: "sig", t: `Tuvo efecto · ${dir}`, baja: w.d < 0 };
  if (w.p < 0.05) return { c: "tend", t: "Se debe a la tendencia, no al cambio" };
  return { c: "no", t: "Sin efecto claro" };
}
/**
 * Ritmo: si cambió la rapidez con que sube o baja (pendiente antes b1 contra después b1 + b3 de la serie interrumpida).
 * Necesita 5 días o más después (si no, el modelo no estima b3) y p < 0.05 del cambio de pendiente. No cambia el resultado.
 */
function ritmo(s) {
  if (!s || !s.pend || !esNum(s.cambioPend)) return { c: "faltan", t: "Ritmo: faltan días" };
  const a = s.pendiente, d = s.pendiente + s.cambioPend;
  if (!(s.pCambio < 0.05)) return { c: "no", t: "Ritmo: sin cambio claro", a, d, p: s.pCambio };
  let t;
  if (a > 0 && d > 0) t = a >= d ? `Ritmo: ${num(a / d, 1)} veces más lento` : `Ritmo: ${num(d / a, 1)} veces más rápido`;
  else if (a > 0) t = "Ritmo: dejó de subir";
  else if (d > 0) t = "Ritmo: empezó a subir";
  else t = d < a ? "Ritmo: baja más rápido" : "Ritmo: baja más lento";
  return { c: "sig", t, a, d, p: s.pCambio, mejor: d < a };
}
/** Primer índice (desde el 7.º día) que sale de promedio + 3 desviaciones de los primeros 6 días; -1 = nunca. */
function aviso(v) {
  if (v.length < 7) return -1;
  const b = v.slice(0, 6), m = media(b), s = Math.sqrt(varianza(b, m));
  return v.findIndex((x, i) => i >= 6 && x > m + 3 * s);
}

// ===================== análisis por motor =====================
/** Días válidos de cada motor (≥ 3 h en marcha), ordenados. */
function porMotor(dias) {
  const M = {};
  for (const r of dias || []) if (+r.horas >= MIN_HORAS && esNum(r.promedio)) {
    r.picosHora = esNum(r.picos) && r.horas > 0 ? r.picos / r.horas : null;   // picos en marcha por hora en marcha
    (M[r.codigo] ??= []).push(r);
  }
  for (const k of Object.keys(M)) M[k].sort((a, b) => (a.dia < b.dia ? -1 : 1));
  return M;
}
const pVariab = (tr) => (tr && tr.ajuste && tr.n >= 7 && esNum(tr.t) ? pT(Math.abs(tr.t), tr.n - 2) : NaN);
const esEvento = (r) => r.minAmarillo > 0 || (esNum(r.pico) && r.pico >= EV_PICO * r.promedio) || (esNum(r.picoArranque) && r.picoArranque >= EV_ARR * r.promedio);
function analizar(l) {
  const n = l.length, T = window.TendCalc;
  const tr = T ? T.tendencia(l.filter((r) => esNum(r.desviacion)).map((r) => ({ dia: r.dia, v: r.desviacion }))) : { estado: "pocos", n };
  const k = Math.min(7, Math.floor(n / 2));
  const w = k >= 2 ? welch(l.slice(0, k).map((r) => r.desviacion), l.slice(-k).map((r) => r.desviacion)) : null;
  const conPico = l.filter((r) => esNum(r.pico)), conArr = l.filter((r) => esNum(r.picoArranque));
  const pmax = conPico.reduce((a, r) => (!a || r.pico > a.pico ? r : a), null);
  const amax = conArr.reduce((a, r) => (!a || r.picoArranque / r.promedio > a.picoArranque / a.promedio ? r : a), null);
  const horas = l.reduce((s, r) => s + r.horas, 0), arr = l.reduce((s, r) => s + r.arranques, 0);
  const segs = l.map((r) => r.segLecturas).filter(esNum).sort((a, b) => a - b);
  const idx = (i) => (i >= 0 ? l[i].dia : null);
  const ip = aviso(l.map((r) => r.promedio)), iv = aviso(l.map((r) => r.desviacion)), ii = aviso(l.map((r) => r.pico ?? r.promedio));
  const prim = [ii, iv].filter((i) => i >= 0);
  // pico típico en marcha (P99): últimos 7 días contra los primeros, con la misma tendencia que la variabilidad
  const lt = l.filter((r) => esNum(r.picoTipico)), kt = Math.min(7, Math.floor(lt.length / 2));
  const trT = T && lt.length ? T.tendencia(lt.map((r) => ({ dia: r.dia, v: r.picoTipico }))) : { estado: "pocos", n: lt.length };
  const pTip = pVariab(trT), tFin = lt.length ? media(lt.slice(-7).map((r) => r.picoTipico)) : null, tIni = kt >= 2 ? media(lt.slice(0, kt).map((r) => r.picoTipico)) : null;
  // picos por hora en marcha: total de picos ÷ total de horas (últimos 7 días y primeros)
  const lh = l.filter((r) => esNum(r.picos)), kh = Math.min(7, Math.floor(lh.length / 2));
  const porHora = (v) => { const h = v.reduce((s, r) => s + r.horas, 0); return h > 0 ? v.reduce((s, r) => s + r.picos, 0) / h : null; };
  // arranques: pico típico (mediana de cada día) y arranques fuertes en el periodo
  const la = l.filter((r) => esNum(r.arranqueTipico)), lf = l.filter((r) => esNum(r.arranquesFuertes));
  const nArr = lf.reduce((s, r) => s + r.arranques, 0), nFue = lf.reduce((s, r) => s + r.arranquesFuertes, 0);
  const trA = T && la.length ? T.tendencia(la.map((r) => ({ dia: r.dia, v: r.arranqueTipico }))) : { estado: "pocos", n: la.length };
  const pArr = pVariab(trA), ka = Math.min(7, Math.floor(la.length / 2));
  const aIni = ka >= 2 ? media(la.slice(0, ka).map((r) => r.arranqueTipico)) : null, aFin = la.length ? media(la.slice(-7).map((r) => r.arranqueTipico)) : null;
  const aSube = pArr < 0.05 && trA.m > 0 && !(esNum(aIni) && aFin - aIni < (MIN_PCT / 100) * aIni);
  const porDia = (v, tr) => (tr.ajuste ? Object.fromEntries(v.map((r, i) => [r.dia, tr.ajuste[i]])) : {});   // recta de tendencia por día
  const pctF = (v) => { const n = v.reduce((s, r) => s + r.arranques, 0); return n > 0 ? (100 * v.reduce((s, r) => s + r.arranquesFuertes, 0)) / n : null; };
  return {
    tip: { n: lt.length, tr: trT, p: pTip, fin: tFin, ini: tIni,
           sube: pTip < 0.05 && trT.m > 0 && !(esNum(tIni) && tFin - tIni < (MIN_PCT / 100) * tIni),
           baja: pTip < 0.05 && trT.m < 0 && !(esNum(tIni) && tIni - tFin < (MIN_PCT / 100) * tIni),
           pct: esNum(tIni) && tIni > 0 && esNum(tFin) ? (100 * (tFin - tIni)) / tIni : null, recta: porDia(lt, trT) },
    ph: { n: lh.length, fin: lh.length ? porHora(lh.slice(-7)) : null, ini: kh >= 2 ? porHora(lh.slice(0, kh)) : null, total: lh.reduce((s, r) => s + r.picos, 0) },
    arrT: { n: la.length, fin: la.length ? media(la.slice(-7).map((r) => r.arranqueTipico)) : null,
            veces: la.length ? media(la.slice(-7).map((r) => r.arranqueTipico / r.promedio)) : null, fuertes: nFue, arranques: nArr,
            tr: trA, p: pArr, sube: aSube, recta: porDia(la, trA), ini: ka >= 2 ? media(la.slice(0, ka).map((r) => r.arranqueTipico)) : null,
            pctFin: lf.length ? pctF(lf.slice(-7)) : null, pctIni: lf.length >= 4 ? pctF(lf.slice(0, Math.min(7, Math.floor(lf.length / 2)))) : null },
    n, tr, w, pmax, amax, eventos: l.filter(esEvento), minAmarillo: l.reduce((s, r) => s + (r.minAmarillo || 0), 0),
    arrHora: horas > 0 ? arr / horas : null, segLecturas: segs.length ? segs[Math.floor(segs.length / 2)] : null,
    aviso: { promedio: idx(ip), variabilidad: idx(iv), pico: idx(ii),
             antes: prim.length > 0 && (ip < 0 || Math.min(...prim) < ip), mismoDia: prim.length > 0 && ip >= 0 && Math.min(...prim) === ip },
    // Variabilidad: misma prueba que el reporte (p exacta de la t de la pendiente, < 0.05, con 7 días o más)
    pVar: pVariab(tr), sube: pVariab(tr) < 0.05 && tr.m > 0, baja: pVariab(tr) < 0.05 && tr.m < 0,
    cambioPct: w && w.ma > 0 ? (100 * w.d) / w.ma : null,
  };
}
const MIN_PCT = 5;                         // pico típico: además de p < 0.05, que el cambio sea de 5 % o más para decir «sube»
/** Día con golpe en marcha: el más alto pasó de 1.4 × el promedio o del amarillo. */
const golpe = (r) => esNum(r.pico) && (r.pico >= EV_PICO * r.promedio || (esNum(r.amarillo) && r.pico > r.amarillo));
const EXTRA = [["picoTipico", "Pico típico en marcha (P99)", "A", 2, 1], ["picosHora", "Picos por hora en marcha", "/h", 1, 1],
               ["arranqueTipico", "Pico típico de arranque", "A", 2, 1]];
const xDia = (dia, base) => (aFecha(dia) - aFecha(base)) / 864e5;
/** Antes contra después de un cambio, con corriente, variabilidad y pico en marcha. */
function efecto(l, c, cambiosMotor) {
  const d0 = diaProd(c.fecha);
  const otros = (cambiosMotor || []).filter((x) => x.id !== c.id && !x.anulado).map((x) => diaProd(x.fecha));
  const ini = otros.filter((x) => x < d0).sort().pop() || "0000", fin = otros.filter((x) => x > d0).sort()[0] || "9999";
  const a = l.filter((r) => r.dia < d0 && r.dia > ini).slice(-VENTANA), b = l.filter((r) => r.dia > d0 && r.dia < fin).slice(0, VENTANA);
  const base = (a[0] || b[0] || { dia: d0 }).dia, t0 = xDia(d0, base);
  const MED = [["promedio", "Corriente", "A", 2, 1], ["desviacion", "Variabilidad", "mA", 0, 1000], ["pico", "Pico en marcha", "A", 2, 1]];
  const medir = ([campo, nombre, u, dec, f]) => {
    const aa = a.filter((r) => esNum(r[campo])), bb = b.filter((r) => esNum(r[campo]));
    if (aa.length < 2 || bb.length < 2) return { campo, nombre, u, dec, f, a: aa, b: bb, w: null, s: null, ver: { c: "faltan", t: "Faltan días" }, ritmo: ritmo(null) };
    const w = welch(aa.map((r) => r[campo]), bb.map((r) => r[campo]));
    const s = its([...aa, ...bb].map((r) => xDia(r.dia, base)), [...aa, ...bb].map((r) => r[campo]), t0);
    return { campo, nombre, u, dec, f, a: aa, b: bb, w, s, ver: veredicto(w, s, aa.length, bb.length), ritmo: ritmo(s) };
  };
  // medidas = las 3 de siempre (gráficas, reporte); extra = solo en la tabla de la pestaña
  return { cambio: c, d0, base, t0, a, b, medidas: MED.map(medir), extra: EXTRA.map(medir) };
}

window.PicosCalc = { porMotor, analizar, efecto, welch, its, veredicto, ritmo, pT, diaProd, EV_PICO, EV_ARR, VENTANA, MIN_DESPUES };

// ===================== estado de la pestaña =====================
const st = { clave: "", hora: 0, datos: null, error: null, cargando: false, bit: null, sel: null, cambio: null, A: null };
const graf = {};
const destruir = (k) => { if (graf[k]) { graf[k].destroy(); delete graf[k]; } };
const M = () => porMotor(st.datos?.dias);
const cambiosDe = (codigo) => (st.bit?.cambios || []).filter((c) => !c.anulado && (c.motores.includes("*") || c.motores.includes(codigo)))
                                                    .sort((a, b) => (a.fecha < b.fecha ? -1 : 1));

async function pedir(url) {                 // fetch ya lleva el perfil (app.js)
  let r;
  try { r = await fetch(url, { cache: "no-store" }); }
  catch { throw new Error("No hay conexión con la página (¿está encendida la compu que la publica?)."); }
  let d = null;
  try { d = await r.json(); } catch { /* sin cuerpo */ }
  if (!r.ok) throw new Error(d?.error || `Error ${r.status}`);
  return d;
}

async function cargar(desde, hasta, bit) {
  st.bit = bit || st.bit;
  const clave = `${desde}|${hasta}`;
  if (st.cargando || (clave === st.clave && st.datos && Date.now() - st.hora < 600_000)) { pintar(); return; }
  st.cargando = true; st.error = null;
  $("pv-estado").textContent = "Calculando picos y variabilidad… (la primera vez lee las lecturas de cada segundo y puede tardar unos minutos)";
  try {
    st.datos = await pedir(`/api/motores/picos?desde=${desde}&hasta=${hasta}`);
    st.clave = clave; st.hora = Date.now();
  } catch (e) { st.error = e.message; st.datos = null; }
  finally { st.cargando = false; }
  pintar();
}

// ===================== pintar =====================
/** Celda «Pico típico en marcha»: últimos 7 días, cambio contra el inicio y si sube de verdad. */
function tipTxt(a) {
  const t = a.tip; if (!esNum(t.fin)) return `<span class="nota">sin dato</span>`;
  const est = t.tr.estado === "pocos" || !esNum(t.p) ? "" : t.sube ? `<b class="pv-rojo">▲ sube</b> · ` : t.baja ? `<b class="pv-baja">▼ baja</b> · ` : "sin cambio · ";
  return `${t.sube ? `<b class="pv-rojo">${num(t.fin, 2)} A</b>` : num(t.fin, 2) + " A"}<span class="pv-sub">${est}${esNum(t.ini) ? `inicio ${num(t.ini, 2)} · ${sg(t.pct, 0)} %` : ""}</span>`;
}
function pintar() {
  const err = $("pv-error");
  err.hidden = !st.error; err.textContent = st.error ? "No se pudieron calcular los picos y la variabilidad: " + st.error : "";
  if (!st.datos) { $("pv-estado").textContent = st.error ? "" : $("pv-estado").textContent; pintarEfecto(); window.Picos.decorarBitacora(); window.Simple?.picosListos(); return; }
  const mm = M(), cods = Object.keys(mm).sort((a, b) => (nombreMotor(a) < nombreMotor(b) ? -1 : 1));
  const A = Object.fromEntries(cods.map((c) => [c, analizar(mm[c])]));
  st.A = A;
  $("pv-estado").textContent = `${diaCorto(st.datos.desde)} a ${diaCorto(st.datos.hasta)} · días con ${MIN_HORAS} h o más en marcha`;
  // tarjetas
  const subeT = cods.filter((c) => A[c].tip.sube);
  const nTip = cods.filter((c) => A[c].tip.n).length;
  const sube = cods.filter((c) => A[c].sube), nEv = cods.reduce((s, c) => s + A[c].eventos.length, 0);
  const topA = cods.filter((c) => A[c].amax).sort((x, y) => A[y].amax.picoArranque / A[y].amax.promedio - A[x].amax.picoArranque / A[x].amax.promedio)[0];
  const topP = cods.filter((c) => A[c].pmax).sort((x, y) => A[y].pmax.pico - A[x].pmax.pico)[0];
  const tile = (cls, l, v, s) => `<div class="tile ${cls}"><span class="t-label">${l}</span><span class="t-valor">${v}</span><span class="t-sub">${s}</span></div>`;
  $("pv-tiles").innerHTML = !cods.length ? "" :
    tile(sube.length ? "pv-mal" : "", "Variabilidad en aumento", `${sube.length} de ${cods.length}`, "motores con subida real (p < 0.05, igual que el reporte)") +
    tile(subeT.length ? "pv-mal" : "", "Pico típico en aumento", nTip ? `${subeT.length} de ${nTip}` : "–",
         nTip ? "pico típico en marcha (P99) con subida real (p < 0.05)" : "sin datos del pico típico en este periodo") +
    tile(nEv ? "pv-mal" : "", "Días con eventos de picos", nEv, `${cods.filter((c) => A[c].eventos.length).length} motores · arriba del amarillo o picos fuertes`) +
    tile("", "Mayor pico de arranque", topA ? `${num(A[topA].amax.picoArranque, 2)} A` : "–",
         topA ? `${esc(nombreMotor(topA))} · ${num(A[topA].amax.picoArranque / A[topA].amax.promedio, 1)} × su promedio · ${dc(A[topA].amax.dia)}` : "") +
    tile("", "Pico en marcha más alto", topP ? `${num(A[topP].pmax.pico, 2)} A` : "–", topP ? `${esc(nombreMotor(topP))} · ${dc(A[topP].pmax.dia)} · fuera de los segundos de arranque` : "");
  // tabla
  $("pv-tb").innerHTML = !cods.length ? `<tr><td colspan="13" class="vacio">No hay días con ${MIN_HORAS} h o más en marcha en este periodo.</td></tr>` : cods.map((c) => {
    const a = A[c], tr = a.tr, l = mm[c];
    const est = tr.estado === "pocos" ? `<span class="z z-sin">● Pocos días</span>` : a.sube ? `<span class="z z-peligro">▲ Sube</span>`
      : a.baja ? `<span class="z z-normal">▼ Baja</span>` : `<span class="z z-sin">● Estable</span>`;
    const ini = a.w ? a.w.ma : null, fin = a.w ? a.w.mb : null;
    const evs = a.eventos.slice(-3).map((r) => dc(r.dia)).join(", ");
    const av = [a.aviso.pico && `pico ${dc(a.aviso.pico)}`, a.aviso.variabilidad && `variab. ${dc(a.aviso.variabilidad)}`, a.aviso.promedio && `promedio ${dc(a.aviso.promedio)}`].filter(Boolean);
    const lento = esNum(a.segLecturas) && a.segLecturas > 30;
    return `<tr data-c="${esc(c)}" class="${st.sel === c ? "sel" : ""}">
      <td><b>${esc(nombreMotor(c))}</b>${lento ? `<span class="pv-sub pv-aviso">datos cada ${num(a.segLecturas, 0)} s: los picos pueden no verse</span>` : ""}</td>
      <td class="num">${esNum(fin) ? num(fin * 1000, 1) + " mA" : "–"}<span class="pv-sub">${esNum(ini) ? `inicio ${num(ini * 1000, 1)} mA · ${sg(a.cambioPct, 0)} %` : ""}</span></td>
      <td>${est}<span class="pv-sub">${Number.isFinite(tr.t) ? `señal ÷ ruido ${num(Math.abs(tr.t), 1)}×` + (esNum(a.pVar) ? ` · ${pTxt(a.pVar)}` : "") : ""}</span><div class="pv-spark"><canvas id="pv-sp-${esc(c)}"></canvas></div></td>
      <td class="num pv-g1">${tipTxt(a)}</td>
      <td class="num">${esNum(a.ph.fin) ? `${a.ph.fin >= 1 ? `<b>${num(a.ph.fin, 1)}</b>` : num(a.ph.fin, 1)}<span class="pv-sub">${esNum(a.ph.ini) ? `inicio ${num(a.ph.ini, 1)}` : ""}${a.ph.total ? ` · ${a.ph.total} en total` : ""}</span>` : "–"}</td>
      <td class="num">${a.pmax ? `${a.pmax.pico >= EV_PICO * a.pmax.promedio ? `<b class="pv-rojo">${num(a.pmax.pico, 2)} A</b>` : num(a.pmax.pico, 2) + " A"}<span class="pv-sub">${dc(a.pmax.dia)}</span>` : "–"}</td>
      <td class="num pv-g1">${esNum(a.arrT.fin) ? `${num(a.arrT.fin, 2)} A<span class="pv-sub">${num(a.arrT.veces, 1)} × el promedio</span>` : "–"}</td>
      <td class="num">${a.arrT.arranques ? `${a.arrT.fuertes ? `<b class="pv-rojo">${a.arrT.fuertes}</b>` : "0"} de ${a.arrT.arranques}<span class="pv-sub">${num((100 * a.arrT.fuertes) / a.arrT.arranques, 0)} %</span>` : "–"}</td>
      <td class="num">${a.amax ? `${a.amax.picoArranque >= EV_ARR * a.amax.promedio ? `<b class="pv-rojo">${num(a.amax.picoArranque, 2)} A</b>` : num(a.amax.picoArranque, 2) + " A"}<span class="pv-sub">${num(a.amax.picoArranque / a.amax.promedio, 1)} × · ${dc(a.amax.dia)}</span>` : "–"}</td>
      <td class="num">${a.minAmarillo > 0 ? `<b class="pv-rojo">${num(a.minAmarillo, 1)}</b>` : "0"}</td>
      <td class="num">${esNum(a.arrHora) ? num(a.arrHora, 1) : "–"}</td>
      <td>${a.eventos.length ? `<b>${a.eventos.length}</b> día${a.eventos.length > 1 ? "s" : ""}<span class="pv-sub">${evs}</span>` : `<span class="nota">ninguno</span>`}</td>
      <td>${a.aviso.antes ? "<b>Sí</b>" : a.aviso.mismoDia ? "Mismo día" : av.length ? "No" : `<span class="nota">sin avisos</span>`}<span class="pv-sub">${av.join(" · ") || "–"}</span></td></tr>`;
  }).join("");
  for (const c of cods) {
    destruir("sp" + c);
    const cv = $("pv-sp-" + c); if (!cv) continue;
    graf["sp" + c] = new Chart(cv, { type: "line", data: { labels: mm[c].map((r) => r.dia), datasets: [{ data: mm[c].map((r) => r.desviacion * 1000), borderColor: A[c].sube ? css("--mal") : css("--texto-3"), borderWidth: 1.4, pointRadius: 0 }] },
      options: { responsive: true, maintainAspectRatio: false, animation: false, events: [], plugins: { legend: { display: false }, tooltip: { enabled: false } }, scales: { x: { display: false }, y: { display: false } } } });
  }
  document.querySelectorAll("#pv-tb tr[data-c]").forEach((r) => (r.onclick = () => motor(r.dataset.c, true)));
  if (!st.sel || !mm[st.sel]) st.sel = cods[0] || null;
  pintarDetalle(); pintarEfecto(); window.Picos.decorarBitacora();
  window.Simple?.picosListos();
}

const opcGraf = (fy) => ({ responsive: true, maintainAspectRatio: false, animation: false, interaction: { mode: "index", intersect: false },
  plugins: { legend: { display: false } }, scales: { x: { grid: { display: false }, ticks: { maxTicksLimit: 9, color: css("--texto-2") } },
                                                     y: { grid: { color: css("--rejilla") }, ticks: { callback: fy, color: css("--texto-2") } } } });

/** Lo que dice cada gráfica del motor, en una línea: rojo = revisar, ámbar = algo puntual, verde = sin cambio. */
function pintarVeredictos(l, a) {
  const caja = (id, nivel, titulo, extra = []) => {
    const ic = { mal: "▲", aviso: "●", ok: "✔", sin: "–" }[nivel];
    $(id).className = `g-veredicto g-v-${nivel}`;
    $(id).innerHTML = `<b>${ic} ${titulo}</b>${extra.filter(Boolean).map((x) => `<span>${x}</span>`).join("")}`;
  };
  const dias = (v) => v.slice(-4).map((r) => dc(r.dia)).join(", ") + (v.length > 4 ? ` y ${v.length - 4} más` : "");
  // variabilidad
  const w = a.w, vtxt = w ? `${num(w.ma * 1000, 0)} → ${num(w.mb * 1000, 0)} mA (${sg(a.cambioPct, 0)} %)` : "";
  if (a.tr.estado === "pocos" || !esNum(a.pVar)) caja("pv-v-var", "sin", "Pocos días para saber si cambia");
  else if (a.sube) caja("pv-v-var", "mal", "Viene subiendo: la corriente corre cada vez menos pareja", [vtxt + ` · ${pTxt(a.pVar)}`, "revisar cadena, lubricación y baleros"]);
  else if (a.baja) caja("pv-v-var", "ok", "Viene bajando: corre más pareja", [vtxt]);
  else if (esNum(a.cambioPct) && a.cambioPct >= 25) caja("pv-v-var", "aviso", `Subió ${sg(a.cambioPct, 0)} %, pero con mucho ruido: todavía no es tendencia confirmada`,
    [vtxt + ` · ${pTxt(a.pVar)}`, "vigílala: si sigue así unos días más, se confirma"]);
  else caja("pv-v-var", "ok", "Estable: sin tendencia real", [vtxt + ` · ${pTxt(a.pVar)}`]);
  // en marcha
  const t = a.tip, ph = a.ph;
  const golpes = l.filter(golpe);
  const masSeguido = esNum(ph.ini) && esNum(ph.fin) && ph.fin >= 1.5 * ph.ini && ph.fin - ph.ini >= 0.3;
  const sMar = [t.sube && `Pico típico: ${num(t.ini, 2)} → ${num(t.fin, 2)} A (${sg(t.pct, 0)} %, ${pTxt(t.p)})`,
                masSeguido && `Picos más seguidos: ${num(ph.ini, 1)} → ${num(ph.fin, 1)} por hora`,
                golpes.length && `Golpes (✕ rojas): ${dias(golpes)}`];
  if (!t.n) caja("pv-v-pic", "sin", "Sin pico típico en este periodo", ["días guardados antes de esta medida", golpes.length && `Golpes aislados: ${dias(golpes)}`]);
  else if (t.sube || masSeguido) caja("pv-v-pic", "mal", t.sube && masSeguido ? "Los picos suben y son más seguidos" : t.sube ? "Los picos vienen subiendo" : "Los picos son cada vez más seguidos",
    [...sMar, "desgaste: revisar cadena (puntos duros, tensión), lubricación y baleros"]);
  else if (golpes.length) caja("pv-v-pic", "aviso", "Sin tendencia, pero hubo golpes aislados", [sMar[2], "revisar qué pasó esos días (atorón, carga, paro)",
    `pico típico ${num(t.fin, 2)} A · ${esNum(ph.fin) ? num(ph.fin, 1) + " picos por hora" : ""}`]);
  else caja("pv-v-pic", "ok", "Sin cambio: los picos se mantienen", [`pico típico ${num(t.fin, 2)} A${esNum(t.pct) ? ` (${sg(t.pct, 0)} % desde el inicio)` : ""} · ${esNum(ph.fin) ? num(ph.fin, 1) + " picos por hora" : ""}`]);
  // arranques
  const r = a.arrT, altos = l.filter((x) => esNum(x.picoArranque) && x.picoArranque >= EV_ARR * x.promedio);
  const muchos = esNum(r.pctFin) && r.pctFin >= 10 && !(esNum(r.pctIni) && r.pctFin < r.pctIni * 1.2);
  const sArr = [r.sube && `Pico típico de arranque: ${num(r.ini, 2)} → ${num(r.fin, 2)} A (${pTxt(r.p)})`,
                muchos && `${num(r.pctFin, 0)} % de los arranques fueron fuertes en los últimos 7 días${esNum(r.pctIni) ? ` (al inicio ${num(r.pctIni, 0)} %)` : ""}`,
                altos.length && `Arranques muy altos (✕ rojas): ${dias(altos)}`];
  if (!r.n) caja("pv-v-arr", "sin", "Sin pico típico de arranque en este periodo", ["días guardados antes de esta medida", altos.length && `Arranques muy altos: ${dias(altos)}`]);
  else if (r.sube || muchos) caja("pv-v-arr", "mal", r.sube ? "Cada vez cuesta más arrancar" : "Muchos arranques fuertes",
    [...sArr, "revisar cadena frenada o con carga, tensión y rampa del variador"]);
  else if (altos.length) caja("pv-v-arr", "aviso", "Arranques parejos, con algunos muy altos", [sArr[2], "un día suelto alto = un arranque con carga; no es tendencia"]);
  else caja("pv-v-arr", "ok", "Sin cambio: arranques parejos", [`pico típico ${num(r.fin, 2)} A (${num(r.veces, 1)} × el promedio)${esNum(r.pctFin) ? ` · ${num(r.pctFin, 0)} % fuertes` : ""}`]);
}

function pintarDetalle() {
  const c = st.sel, l = c ? M()[c] : null, a = c ? st.A?.[c] : null, cont = $("pv-det");
  ["var", "pic", "pich", "arr", "arrf"].forEach(destruir);
  cont.hidden = !l || !a;
  if (!l || !a) return;
  document.querySelectorAll("#pv-tb tr[data-c]").forEach((r) => r.classList.toggle("sel", r.dataset.c === c));
  $("pv-det-tit").textContent = `${nombreMotor(c)} · picos y variabilidad`;
  const tr = a.tr;
  $("pv-det-sub").textContent = `${a.n} días con datos` + (a.w ? ` · variabilidad ${num(a.w.ma * 1000, 0)} → ${num(a.w.mb * 1000, 0)} mA (${sg(a.cambioPct, 0)} %)` : "") +
    (Number.isFinite(tr.t) ? ` · señal ÷ ruido ${num(Math.abs(tr.t), 1)}×` + (esNum(a.pVar) ? ` (${pTxt(a.pVar)}: ${a.sube ? "sube de verdad" : a.baja ? "baja de verdad" : "sin tendencia real"})` : "") : "") + (esNum(a.arrHora) ? ` · ${num(a.arrHora, 1)} arranques por hora en marcha` : "") +
    (esNum(a.tip.fin) ? ` · pico típico ${num(a.tip.fin, 2)} A` : "") + (esNum(a.ph.fin) ? ` · ${num(a.ph.fin, 1)} picos por hora` : "");
  const lab = l.map((r) => diaCorto(r.dia));
  pintarVeredictos(l, a);
  const leyenda = { display: true, position: "bottom", labels: { boxWidth: 12, boxHeight: 8, color: css("--texto-2"), font: { size: 11 },
    generateLabels: (ch) => Chart.defaults.plugins.legend.labels.generateLabels(ch).map((it) => {      // ✕ para los picos, raya para las líneas
      const d = ch.data.datasets[it.datasetIndex];
      return d.pointStyle === "crossRot" ? { ...it, pointStyle: "crossRot", fillStyle: gris, strokeStyle: gris, lineWidth: 2 }
                                         : { ...it, pointStyle: "line", strokeStyle: d.borderColor, lineWidth: Math.max(2, d.borderWidth || 2) }; }),
    usePointStyle: true, pointStyleWidth: 18 } };
  const ancho = (sc) => { sc.width = 60; };                       // mismo ancho de eje: la gráfica y su barra de abajo quedan alineadas
  const opc = (fy, ley = true) => { const o = opcGraf(fy); o.plugins.legend = ley ? leyenda : { display: false }; o.scales.y.afterFit = ancho; return o; };
  const recta = (mapa, label) => ({ label, data: l.map((r) => mapa[r.dia] ?? null), borderColor: css("--te-tend"), backgroundColor: css("--te-tend"),
                                    borderDash: [6, 4], borderWidth: 1.6, pointRadius: 0, spanGaps: true });
  const gris = css("--texto-3"), rojo = css("--mal"), azul = css("--serie-1");
  /** ✕ = el más alto del día: rojo y más grande si pasó el límite (evento), gris si no. */
  const cruces = (label, campo, esMalo) => { const malo = l.map(esMalo);
    return { label, data: l.map((r) => r[campo]), showLine: false, pointStyle: "crossRot", borderWidth: 2,
             pointRadius: malo.map((m) => (m ? 5 : 3)), pointHoverRadius: 6,
             borderColor: malo.map((m) => (m ? rojo : gris)), backgroundColor: malo.map((m) => (m ? rojo : gris)) }; };
  // VARIABILIDAD
  const ds = [{ label: "Variabilidad del día", data: l.map((r) => r.desviacion * 1000), borderColor: a.sube ? rojo : azul, backgroundColor: a.sube ? rojo : azul, pointRadius: 2.5, borderWidth: 2 }];
  if (tr.ajuste) ds.push({ label: "Tendencia", data: tr.ajuste.map((v) => v * 1000), borderColor: css("--te-tend"), backgroundColor: css("--te-tend"), borderDash: [6, 4], borderWidth: 1.6, pointRadius: 0 });
  graf.var = new Chart($("pv-g-var"), { type: "line", data: { labels: lab, datasets: ds }, options: opc((v) => num(v, 0) + " mA") });
  // EN MARCHA: pico típico (P99) y su tendencia; ✕ = el más alto del día (rojo = ≥ 1.4 × el promedio); abajo, picos por hora
  const am = l.map((r) => r.amarillo).find(esNum);
  graf.pic = new Chart($("pv-g-pic"), { type: "line", data: { labels: lab, datasets: [
    { label: "Pico típico (P99)", data: l.map((r) => r.picoTipico ?? null), borderColor: a.tip.sube ? rojo : azul, backgroundColor: a.tip.sube ? rojo : azul, pointRadius: 2.5, borderWidth: 2.4 },
    recta(a.tip.recta, "Tendencia"),
    cruces("Pico más alto del día", "pico", golpe),
    { label: "Promedio del día", data: l.map((r) => r.promedio), borderColor: gris, backgroundColor: gris, pointRadius: 0, borderWidth: 1.2 },
    ...(esNum(am) ? [{ label: "Amarillo (límite)", data: l.map(() => am), borderColor: css("--te-amar"), backgroundColor: css("--te-amar"), borderDash: [3, 3], pointRadius: 0, borderWidth: 1.4 }] : [])] },
    options: opc((v) => num(v, 1) + " A") });
  const oPh = opc((v) => num(v, 1), false);
  oPh.plugins.tooltip = { callbacks: { label: (it) => { const r = l[it.dataIndex]; return esNum(r.picos) ? `${num(r.picosHora, 1)} picos por hora (${r.picos} en ${num(r.horas, 1)} h)` : "sin dato"; } } };
  graf.pich = new Chart($("pv-g-pich"), { type: "bar", data: { labels: lab, datasets: [
    { label: "Picos por hora", data: l.map((r) => r.picosHora ?? null), backgroundColor: alfa(azul, 0.5), borderWidth: 0 }] }, options: oPh });
  // ARRANQUES: pico típico de arranque y su tendencia; ✕ = el arranque más alto (rojo = ≥ 1.8 × el promedio); abajo, % de arranques fuertes
  graf.arr = new Chart($("pv-g-arr"), { type: "line", data: { labels: lab, datasets: [
    { label: "Pico típico de arranque", data: l.map((r) => r.arranqueTipico ?? null), borderColor: a.arrT.sube ? rojo : azul, backgroundColor: a.arrT.sube ? rojo : azul, pointRadius: 2.5, borderWidth: 2.4 },
    recta(a.arrT.recta, "Tendencia"),
    cruces("Arranque más alto del día", "picoArranque", (r) => esNum(r.picoArranque) && r.picoArranque >= EV_ARR * r.promedio),
    { label: "Promedio del día", data: l.map((r) => r.promedio), borderColor: gris, backgroundColor: gris, pointRadius: 0, borderWidth: 1.2 }] },
    options: opc((v) => num(v, 1) + " A") });
  const oAf = opc((v) => num(v, 0) + " %", false);
  oAf.plugins.tooltip = { callbacks: { label: (it) => { const r = l[it.dataIndex]; return esNum(r.arranquesFuertes) ? `${r.arranquesFuertes} de ${r.arranques} arranques fuertes (${num(it.raw, 0)} %)` : "sin dato"; } } };
  graf.arrf = new Chart($("pv-g-arrf"), { type: "bar", data: { labels: lab, datasets: [
    { label: "Arranques fuertes (%)", data: l.map((r) => (esNum(r.arranquesFuertes) && r.arranques > 0 ? (100 * r.arranquesFuertes) / r.arranques : null)),
      backgroundColor: alfa(rojo, 0.45), borderWidth: 0 }] }, options: oAf });
  const que = (r) => [r.minAmarillo > 0 ? `${num(r.minAmarillo, 1)} min arriba del amarillo` : null,
                      esNum(r.picoArranque) && r.picoArranque >= EV_ARR * r.promedio ? `arranque ${num(r.picoArranque / r.promedio, 1)} × el promedio` : null,
                      esNum(r.pico) && r.pico >= EV_PICO * r.promedio ? `pico ${num(r.pico / r.promedio, 1)} × en marcha` : null].filter(Boolean).join(" · ");
  $("pv-ev").innerHTML = a.eventos.length ? a.eventos.map((r) => `<tr><td>${diaCorto(r.dia)}</td><td class="num">${num(r.promedio, 2)} A</td><td class="num">${num(r.pico, 2)} A</td>
      <td class="num">${num(r.picoArranque, 2)} A</td><td class="num">${num(r.minAmarillo, 1)}</td><td>${que(r)}</td></tr>`).join("")
    : `<tr><td colspan="6" class="vacio">Sin eventos en el periodo.</td></tr>`;
}

// ===================== ¿el cambio tuvo efecto? =====================
function pintarEfecto() {
  ["ef0", "ef1", "ef2"].forEach(destruir);
  const sel = $("ef-motor"), mm = M(), cods = Object.keys(mm).sort((a, b) => (nombreMotor(a) < nombreMotor(b) ? -1 : 1));
  sel.replaceChildren(...cods.map((c) => new Option(nombreMotor(c), c))); if (st.sel) sel.value = st.sel;
  sel.onchange = () => motor(sel.value, false);
  const c = st.sel, l = c ? mm[c] : null;
  const cambios = c ? cambiosDe(c) : [];
  const dentro = l ? cambios.filter((x) => { const d = diaProd(x.fecha); return d >= st.datos.desde && d <= st.datos.hasta; }) : [];
  $("ef-tit").textContent = c ? `${nombreMotor(c)} · ¿el cambio tuvo efecto?` : "¿El cambio tuvo efecto?";
  const vacio = $("ef-vacio"), cuerpo = $("ef-cuerpo");
  if (!st.datos || !l || !dentro.length) {
    cuerpo.hidden = true; vacio.hidden = false;
    vacio.textContent = st.error ? "Sin datos de picos y variabilidad." : !st.datos ? "Cargando…"
      : !l ? "Escoge un motor." : cambios.length ? "Este motor no tiene cambios de la bitácora dentro del periodo escogido (cambia el periodo arriba para verlos)."
      : "Este motor no tiene cambios registrados en la bitácora.";
    $("ef-sel").replaceChildren(); return;
  }
  vacio.hidden = true; cuerpo.hidden = false;
  if (!st.cambio || !dentro.some((x) => x.id === st.cambio)) st.cambio = dentro[dentro.length - 1].id;
  $("ef-sel").innerHTML = dentro.map((x) => `<button type="button" class="btn-sec ef-btn${x.id === st.cambio ? " on" : ""}" data-id="${esc(x.id)}" aria-pressed="${x.id === st.cambio}">
    ${dc(diaProd(x.fecha))} · ${esc(x.tipo)} · ${x.reinicia ? "↺ reinicia" : "solo anotado"}</button>`).join("");
  document.querySelectorAll(".ef-btn").forEach((b) => (b.onclick = () => { st.cambio = b.dataset.id; pintarEfecto(); }));
  const cam = dentro.find((x) => x.id === st.cambio), E = efecto(l, cam, cambios);
  E.medidas.forEach((m, i) => {
    $("ef-n" + i).textContent = m.nombre;
    const cv = $("ef-g" + i), todos = [...m.a, ...m.b];
    if (!todos.length) return;
    const col = m.ver.c === "sig" ? (m.ver.baja ? css("--g-verde") || "#2e7d4f" : css("--mal")) : css("--texto-3");
    const xs = (r) => xDia(r.dia, E.base) - E.t0;
    const ds = [{ type: "scatter", data: todos.map((r) => ({ x: xs(r), y: r[m.campo] * m.f })), pointRadius: 3.2,
                  backgroundColor: [...m.a.map(() => css("--texto-3")), ...m.b.map(() => css("--serie-1"))] }];
    if (m.w) ds.push({ type: "line", data: [{ x: xs(m.a[0]), y: m.w.ma * m.f }, { x: 0, y: m.w.ma * m.f }], borderColor: css("--texto-3"), borderWidth: 2, pointRadius: 0 },
                     { type: "line", data: [{ x: 0, y: m.w.mb * m.f }, { x: xs(m.b[m.b.length - 1]), y: m.w.mb * m.f }], borderColor: col, borderWidth: 2, pointRadius: 0 });
    graf["ef" + i] = new Chart(cv, { data: { datasets: ds }, plugins: [{ id: "cero", afterDraw(ch) { const { ctx, chartArea: ar, scales: { x } } = ch, px = x.getPixelForValue(0);
        ctx.save(); ctx.strokeStyle = css("--mal"); ctx.setLineDash([5, 4]); ctx.beginPath(); ctx.moveTo(px, ar.top); ctx.lineTo(px, ar.bottom); ctx.stroke(); ctx.restore(); } }],
      options: { responsive: true, maintainAspectRatio: false, animation: false, plugins: { legend: { display: false },
        tooltip: { callbacks: { label: (it) => `${it.raw.x > 0 ? "+" : ""}${num(it.raw.x, 0)} días: ${num(it.raw.y, m.dec)} ${m.u}` } } },
        scales: { x: { type: "linear", grid: { display: false }, title: { display: true, text: "días respecto al cambio", color: css("--texto-2") }, ticks: { callback: (v) => (v > 0 ? "+" + v : v), color: css("--texto-2") } },
                  y: { grid: { color: css("--rejilla") }, ticks: { callback: (v) => num(v, m.f > 1 ? 0 : 1) + " " + m.u, color: css("--texto-2") } } } } });
  });
  const fmt = (m, v) => (esNum(v) ? num(v * m.f, m.dec) + " " + m.u : "–");
  $("ef-na").textContent = E.a.length ? `${E.a.length} días (${dc(E.a[0].dia)}–${dc(E.a[E.a.length - 1].dia)})` : "0 días";
  $("ef-nd").textContent = E.b.length ? `${E.b.length} días (${dc(E.b[0].dia)}–${dc(E.b[E.b.length - 1].dia)})` : "0 días";
  $("ef-tb").innerHTML = [...E.medidas, ...E.extra].map((m) => `<tr><td><b>${m.nombre}</b></td><td class="num">${m.w ? fmt(m, m.w.ma) : "–"}</td>
    <td class="num"><b>${m.w ? fmt(m, m.w.mb) : "–"}</b><span class="pv-sub">${m.w ? pTxt(m.w.p) : ""}</span></td>
    <td class="num">${m.w && m.w.ma ? sg((100 * m.w.d) / m.w.ma, 0) + " %" : "–"}</td>
    <td class="num">${m.s && esNum(m.s.salto) ? (m.s.salto > 0 ? "+" : m.s.salto < 0 ? "−" : "") + fmt(m, Math.abs(m.s.salto)) : "–"}<span class="pv-sub">${m.s ? pTxt(m.s.p) : ""}</span></td>
    <td><b class="ef-v ef-${m.ver.c}">${m.ver.t}</b></td>
    <td>${ritmoTxt(m)}</td></tr>`).join("");
  const co = E.medidas[0];
  $("ef-lect").innerHTML = !co.w ? "Faltan días antes o después del cambio para compararlo."
    : `Después de «${esc(cam.tipo)}» (${dc(E.d0)}) el promedio de la corriente ${co.w.d < 0 ? "bajó" : "subió"} <b>${num(Math.abs(co.w.d), 2)} A</b> (${pTxt(co.w.p)})` +
      (co.s && esNum(co.s.salto) ? ` y el salto en la recta, quitando lo que ya venía subiendo o bajando, es de <b>${sg(co.s.salto, 2)} A</b> (${pTxt(co.s.p)})` : "") +
      `. <b>Resultado: ${co.ver.t.toLowerCase()}.</b>` +
      (co.ritmo?.c === "sig" ? ` <b>${co.ritmo.t}</b>: subía ${sg(co.ritmo.a * 7, 2)} A por semana y ahora ${sg(co.ritmo.d * 7, 2)} (${pTxt(co.ritmo.p)}).`
        : co.ritmo?.c === "no" ? " El ritmo de subida no cambió de forma clara." : "") +
      (E.b.length < MIN_DESPUES ? ` Solo hay ${E.b.length} día${E.b.length === 1 ? "" : "s"} después: se puede concluir a partir de ${MIN_DESPUES}.` : "") +
      (cam.reinicia ? " Este cambio <b>reinicia</b> la tendencia de la predicción." : " Este cambio <b>no reinicia</b> la tendencia de la predicción.");
}

/** Texto de la columna «Ritmo»: pendiente antes → después, por semana, y si cambió de verdad. */
function ritmoTxt(m) {
  const r = m.ritmo; if (!r || r.c === "faltan") return `<span class="nota">faltan días</span>`;
  const sem = (v) => sg(v * 7 * m.f, m.f > 1 ? 1 : Math.abs(v * 7) < 0.05 ? 3 : 2);
  return `${sem(r.a)} → <b>${sem(r.d)}</b> ${m.u}/sem<span class="pv-sub">${r.c === "sig" ? `<b class="ef-v ef-sig">${r.t.replace("Ritmo: ", "")}</b>` : "sin cambio claro"} · ${pTxt(r.p)}</span>`;
}

function motor(codigo, desplazar) {
  if (!codigo) return;
  st.sel = codigo; st.cambio = null;
  if (st.datos) { pintarDetalle(); pintarEfecto(); }
  if (desplazar) $("pv-det").scrollIntoView({ behavior: "smooth", block: "nearest" });
}

/** Columna «Efecto» de la tabla de la bitácora: el resultado para la corriente de cada motor del cambio. */
function decorarBitacora() {
  const mm = st.datos ? M() : null;
  document.querySelectorAll("#bi-tb td.bi-efecto").forEach((td) => {
    const c = (st.bit?.cambios || []).find((x) => x.id === td.dataset.id);
    if (!c || c.anulado) { td.textContent = "–"; return; }
    if (!mm) { td.innerHTML = `<span class="nota">${st.error ? "sin datos" : "calculando…"}</span>`; return; }
    const mots = c.motores.includes("*") ? Object.keys(mm) : c.motores.filter((m) => mm[m]);
    const d0 = diaProd(c.fecha);
    if (!mots.length || d0 < st.datos.desde || d0 > st.datos.hasta) { td.innerHTML = `<span class="nota">fuera del periodo</span>`; return; }
    const res = mots.map((m) => { const x = efecto(mm[m], c, cambiosDe(m)).medidas[0]; return { m, v: x.ver, r: x.ritmo }; });
    const fuertes = res.filter((r) => r.v.c === "sig");
    td.innerHTML = c.motores.includes("*")
      ? `<span>${fuertes.length} de ${res.length} motores con efecto</span>`
      : res.map((r) => `<span class="bi-salto">${res.length > 1 ? esc(nombreMotor(r.m)) + ": " : ""}<span class="ef-v ef-${r.v.c}">${r.v.t}</span>${r.r?.c === "sig" ? ` · <b>${esc(r.r.t.replace("Ritmo: ", "ritmo "))}</b>` : ""}</span>`).join("");
  });
}

/** Para la vista simple (simple.js): estado de los picos y el efecto de un cambio para un motor. */
function estado() { return { datos: st.datos, error: st.error, cargando: st.cargando, A: st.A || {}, M: st.datos ? M() : {} }; }
function efectoDe(codigo, c) {
  const mm = st.datos ? M() : null; if (!mm || !mm[codigo]) return null;
  const d0 = diaProd(c.fecha); if (d0 < st.datos.desde || d0 > st.datos.hasta) return null;
  return efecto(mm[codigo], c, cambiosDe(codigo));
}
function cambio(id) { st.cambio = id; if (st.datos) pintarEfecto(); }

window.Picos = { cargar, motor, decorarBitacora, estado, efectoDe, cambio, bitacora: (b) => { st.bit = b; if (st.datos) pintar(); else decorarBitacora(); } };
})();
