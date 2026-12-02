/* RESUMEN DEL TURNO: tarjeta en el menú de máquinas y una hoja por turno (o el día completo) con lo importante de
   cada máquina: Conveyor, estaciones de carga y descarga, motores, hornos (GAT) y Groover. No calcula nada nuevo: pide
   las mismas consultas de cada pestaña (Paros, Tendencias, hornos, Groover, Gas) y usa sus mismos cálculos
   (window.TendCalc para la predicción de los motores, window.ArranquesHornos para los arranques). Cada perfil ve
   solo los bloques de las máquinas que tiene. «Descargar PDF» copia la hoja tal como se ve.
   Turnos: 1 = 07:00–16:30, 2 = 16:30–01:00, 3 = 01:00–07:00 (día de producción de 07:00 a 07:00). */
(() => {
"use strict";

const LOC = "es-MX", nfs = {};
const num = (v, d = 1) => (esNum(v) && isFinite(v) ? (nfs[d] ??= new Intl.NumberFormat(LOC, { minimumFractionDigits: d, maximumFractionDigits: d })).format(v) : "–");
const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const hhmm = (ms) => new Date(ms).toLocaleTimeString(LOC, { hour: "2-digit", minute: "2-digit", hour12: false });
const minTxt = (m) => { if (!esNum(m)) return "–"; m = Math.round(m); return m >= 60 ? `${Math.floor(m / 60)} h${m % 60 ? " " + (m % 60) + " min" : ""}` : `${m} min`; };
const TURNOS = { 1: ["07:00", "16:30"], 2: ["16:30", "01:00"], 3: ["01:00", "07:00"], 0: ["07:00", "07:00"] };
const NOMBRE_T = (t) => (t ? `Turno ${t}` : "Día completo");
const DIAS_L = ["domingo", "lunes", "martes", "miércoles", "jueves", "viernes", "sábado"];
const MESES = ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

window.esResumen = (clave) => clave === "resumen";

// ---------- ventanas de tiempo
const msDe = (dia, hm, masDia = 0) => { const [y, m, d] = dia.split("-").map(Number), [h, mi] = hm.split(":").map(Number); return new Date(y, m - 1, d + masDia, h, mi).getTime(); };
function ventana(dia, t) {
  if (t === 1) return [msDe(dia, "07:00"), msDe(dia, "16:30")];
  if (t === 2) return [msDe(dia, "16:30"), msDe(dia, "01:00", 1)];
  if (t === 3) return [msDe(dia, "01:00", 1), msDe(dia, "07:00", 1)];
  return [msDe(dia, "07:00"), msDe(dia, "07:00", 1)];
}
const anterior = (dia, t) => (t === 0 ? [sumarDias(dia, -1), 0] : t === 1 ? [sumarDias(dia, -1), 3] : [dia, t - 1]);
function ahoraProd() {
  const f = new Date(), h = f.getHours() * 60 + f.getMinutes();
  const g = new Date(f); g.setHours(g.getHours() - 7);
  const dia = iso(g), t = h >= 420 && h < 990 ? 1 : h >= 60 && h < 420 ? 3 : 2;
  return { dia, t };
}
const turnoDeMs = (ms) => { const f = new Date(ms), h = f.getHours() * 60 + f.getMinutes(); return h >= 420 && h < 990 ? 1 : h >= 60 && h < 420 ? 3 : 2; };

// ---------- estado
const S = { dia: null, t: null, cache: {}, datos: null, cargando: 0, pidio: 0 };
const pedirC = async (url, vida = 120_000) => {          // cache corto: la hoja pide lo mismo al cambiar de turno
  const c = S.cache[url]; if (c && Date.now() - c.t < vida) return c.p;
  const p = pedir(url); S.cache[url] = { t: Date.now(), p }; p.catch(() => delete S.cache[url]); return p;
};
const intentar = async (fn) => { try { return { ok: await fn() }; } catch (e) { return { error: e.message || String(e) }; } };

// ======================= cálculo de cada bloque =======================
/** Conveyor y estaciones: /api/paros del día (por turno o el día completo) y del turno anterior. */
async function bloqueConveyor(dia, t) {
  const P = await pedirC(`/api/paros?desde=${dia}&hasta=${dia}`);
  const [da, ta] = anterior(dia, t);
  const PA = await pedirC(`/api/paros?desde=${da}&hasta=${da}`).catch(() => null);
  const de = (X, tt) => (!X ? null : tt === 0 ? X.rango : (X.por_turno || []).find((x) => x.turno === tt) || null);
  const r = de(P, t), ra = de(PA, ta);
  const fallas = (P.top || []).filter((x) => x.clase === "falla" && (t === 0 || x.turno === t)).sort((a, b) => b.minutos - a.minutos);
  const ciclo = (x, e) => (x && x[e + "_carritos"] ? x[e + "_min_activa"] / x[e + "_carritos"] : null);
  const horasEnc = (x) => (x ? (x.min_total - (x.min_apagado || 0) - (x.min_sin_dato || 0)) / 60 : null);
  const est = (e) => ({ uso: r?.[e + "_uso"], inactiva: r?.[e + "_min_inactiva_operando"] ?? r?.[e + "_min_inactiva"], ciclo: ciclo(r, e), cicloAnt: ciclo(ra, e),
                        carritos: r?.[e + "_carritos"], porHora: r && horasEnc(r) > 0 && esNum(r[e + "_carritos"]) ? r[e + "_carritos"] / horasEnc(r) : null });
  return { r, ra, larga: fallas[0] || null, c: est("c"), d: est("d") };
}
async function bloqueProduccion(dia, t) {
  const [p, djs] = await Promise.all([pedirC(`/api/resumen/produccion?dia=${dia}&turno=${t}`), puede("tablero") ? pedirC(`/api/djs?dia=${dia}`).catch(() => null) : null]);
  return { ...p, djs: djs?.filas ? djs.filas.length : null };
}
/** Motores: la misma tendencia y predicción de Tendencias (30 días que terminan en el día), y el próximo mantenimiento por horas. */
async function bloqueMotores(dia) {
  const desde = sumarDias(dia, -29);
  const [D, bit] = await Promise.all([pedirC(`/api/tendencias?desde=${desde}&hasta=${dia}`, 300_000), pedirC("/api/bitacora", 300_000).catch(() => ({ cambios: [] }))]);
  const TC = window.TendCalc; if (!TC) throw new Error("falta el cálculo de Tendencias");
  const lista = TC.motores(D).map((def) => {
    const tr = TC.analizar(def, D, bit), pr = tr && !tr.recien ? TC.pronostico(tr, def.motor) : null, mo = def.motor;
    const serie = def.serie(D), ult = serie[serie.length - 1];
    const dRojo = !pr?.rojo ? null : pr.rojo.ya ? 0 : pr.rojo.dias ?? null, dAm = !pr?.amarillo ? null : pr.amarillo.ya ? 0 : pr.amarillo.dias ?? null;
    const enRojo = ult && esNum(mo.rojo) && ult.v >= mo.rojo, enAm = ult && esNum(mo.amarillo) && ult.v >= mo.amarillo;
    const k = tr?.puntos?.length > 1 ? (new Date(tr.puntos[tr.n - 1].dia) - new Date(tr.puntos[0].dia)) / 864e5 / (tr.n - 1) || 1 : 1;
    const urg = enRojo ? 0 : esNum(dRojo) && dRojo <= 30 ? 1 : enAm ? 2 : esNum(dAm) && dAm <= 30 ? 3 : tr?.estado === "alza" && esNum(dAm) && dAm <= 90 ? 4 : 9;
    return { t: def.t, codigo: mo.codigo, ult, mo, tr, pr, dRojo, dAm, enRojo, enAm, urg, semana: tr?.ajuste && tr.estado === "alza" ? (tr.m / k) * 7 : null };
  }).sort((a, b) => a.urg - b.urg || (a.dRojo ?? 1e9) - (b.dRojo ?? 1e9));
  // próximo mantenimiento por horas de marcha (mismo cálculo de la vista simple)
  let prox = null;
  try {
    const I = await pedirC("/api/mantenimiento/intervalos", 300_000), iv = I.intervalos || {};
    const tipos = Object.keys(iv).filter((x) => iv[x] > 0);
    if (tipos.length) {
      const dp = (f) => { const x = new Date(f); x.setHours(x.getHours() - 7); return iso(x); };
      let d0 = sumarDias(dia, -28);
      for (const c of bit.cambios || []) if (!c.anulado && tipos.includes(c.tipo)) { const x = dp(c.fecha); if (x < d0) d0 = x; }
      const H = await pedirC(`/api/motores/horas?desde=${d0}`, 300_000), porM = {};
      for (const r of H.dias || []) (porM[r.codigo] ??= []).push(r);
      const horas = (cod, a) => (porM[cod] || []).reduce((s, r) => s + (r.dia > a ? r.horas : 0), 0);
      const hDia = (cod) => (porM[cod] || []).reduce((s, r) => s + (r.dia > sumarDias(dia, -29) ? r.horas : 0), 0) / 28;
      for (const m of lista) for (const tipo of tipos) {
        const c = (bit.cambios || []).filter((x) => !x.anulado && x.tipo === tipo && (x.motores.includes("*") || x.motores.includes(m.codigo))).sort((a, b) => (a.fecha < b.fecha ? 1 : -1))[0];
        if (!c) continue;
        const faltan = iv[tipo] - horas(m.codigo, dp(c.fecha)), hd = hDia(m.codigo);
        if (!prox || faltan < prox.faltan) prox = { tipo, motor: m.t, faltan, fecha: faltan > 0 && hd > 0 ? sumarDias(iso(new Date()), Math.ceil(faltan / hd)) : null };
      }
    }
  } catch { /* sin intervalos */ }
  return { lista, prox };
}
/** Un horno: temperatura (promedio de las zonas activas contra el set point), zonas fuera de tolerancia, arranques y gas. */
async function bloqueHorno(m, dia, t, ini, fin) {
  const out = { m, temp: null, arr: null, gas: null };
  const dentro7 = Date.now() - ini < 6.9 * 86400e3;
  const [T, A] = await Promise.all([
    m.zonas > 0 && dentro7 ? pedirC(`/api/hornos/${m.clave}/temperaturas?horas=168`, 300_000).catch(() => null) : null,
    pedirC(`/api/hornos/${m.clave}/arranques?desde=${sumarDias(dia, -29)}&hasta=${dia}`, 300_000).catch(() => null)]);
  if (T?.puntos?.length) {
    const tol = T.tolerancia, seg = T.seg, fuera = T.zonas.map(() => 0);
    let s = 0, n = 0, ss = 0, ns = 0;
    T.puntos.forEach((p, k) => {
      if (p[0] < ini || p[0] >= fin) return;
      let a = 0, na = 0, b = 0, nb = 0;
      T.zonas.forEach((z, i) => {
        const pv = p[1 + 2 * i], sp = p[2 + 2 * i], act = T.activos?.[k]?.[i];
        if (esNum(sp)) { b += sp; nb++; }
        if (esNum(pv) && act !== 0) { a += pv; na++; if (act === 1 && esNum(sp) && Math.abs(pv - sp) > tol) fuera[i] += seg / 60; }
      });
      if (na) { s += a / na; n++; } if (nb) { ss += b / nb; ns++; }
    });
    const zf = fuera.map((v, i) => ({ n: i + 1, min: v })).filter((x) => x.min >= 1).sort((a, b) => b.min - a.min);
    out.temp = { pv: n ? s / n : null, sp: ns ? ss / ns : null, unidad: T.unidad || "°", tol, fuera: zf };
  }
  if (A) {
    const R = window.ArranquesHornos?.analizar(A);
    const enT = (A.arranques || []).filter((a) => a.t0 >= ini && a.t0 < fin);
    out.arr = { lista: enT, velProm: R?.velProm, n30: R?.ok.length || 0, unidad: A.config?.unidad || "°" };
  }
  return out;
}
async function gasDelDia(dia, t) {
  const G = await pedirC(`/api/gas?desde=${dia}&hasta=${dia}`);
  const d = (G.dias || [])[0]; if (!d) return null;
  const q = t === 0 ? d.q : d.turnos?.[t - 1]?.q; if (!q) return null;
  const porHorno = {};
  (G.quemadores || []).forEach((x, i) => { const v = q[i] || []; const h = (porHorno[x.horno] ??= { m3: 0, costo: 0, conCosto: true }); h.m3 += v[0] || 0; if (v[1] == null) h.conCosto = false; else h.costo += v[1]; });
  return porHorno;
}
async function bloqueGroover(m, dia, t) {
  const F = await pedirC(`/api/focos/${m.clave}?desde=${dia}&hasta=${dia}`);
  const d = (F.dias || [])[0]; if (!d) return null;
  const r = t === 0 ? d.total : d.turnos?.[t - 1]?.r;
  let coinc = null, apag = null;
  for (const L of config.maquinasLogica || []) if (L.focos === m.clave && puede(L.clave)) {
    const X = await pedirC(`/api/logica/${L.clave}?desde=${dia}&hasta=${dia}`).catch(() => null);
    coinc = X?.comparar?.dias?.[0]?.op1?.coincidePct ?? null;
    const dl = X?.op1?.dias?.[0]; const rl = t === 0 ? dl?.total : dl?.turnos?.[t - 1]?.r; apag = rl?.seg?.apag ?? null;
  }
  return { m, r, coinc, apag };
}

// ======================= armar la hoja =======================
async function cargar() {
  const { dia, t } = S, [ini, fin] = ventana(dia, t), pide = ++S.pidio;
  $("rs-hoja").classList.add("rs-cargando");
  $("rs-estado").textContent = "Leyendo…";
  const hornos = (config.maquinasHornos || []).filter((m) => puede(m.clave));
  const focos = (config.maquinasFocos || []).filter((m) => puede(m.clave));
  const verConv = puede("paros") || puede("estaciones");
  const [conv, prod, mot, ...resto] = await Promise.all([
    verConv ? intentar(() => bloqueConveyor(dia, t)) : null,
    puede("tablero") || puede("resumen") ? intentar(() => bloqueProduccion(dia, t)) : null,
    puede("tendmaq") ? intentar(() => bloqueMotores(dia)) : null,
    ...hornos.map((m) => intentar(() => bloqueHorno(m, dia, t, ini, fin))),
    ...focos.map((m) => intentar(() => bloqueGroover(m, dia, t))),
    config.gas && hornos.length ? intentar(() => gasDelDia(dia, t)) : null,
  ]);
  if (pide !== S.pidio) return;                                       // ya se pidió otro turno
  const H = resto.slice(0, hornos.length), G = resto.slice(hornos.length, hornos.length + focos.length), gas = resto[hornos.length + focos.length];
  S.datos = { dia, t, ini, fin, conv, prod, mot, H, G, gas, hecho: Date.now() };
  pintar();
}

const pill = (txt, c = "") => `<span class="rs-pill ${c}">${txt}</span>`;
const k = (v, l) => `<div><b>${v}</b><span>${l}</span></div>`;
const err = (r, que) => `<p class="nota rs-err">No se pudo leer ${que}: ${esc(r.error)}</p>`;
const ir = (tab, txt) => `<button type="button" class="rs-ir" data-ir="${esc(tab)}" title="Abrir la pestaña">${txt} ›</button>`;

function pintar() {
  const X = S.datos; if (!X) return;
  const { dia, t, ini, fin } = X, ahora = Date.now();
  const estado = ahora < ini ? "aún no empieza" : ahora < fin ? "en curso" : "cerrado";
  const f = aFecha(dia);
  $("rs-tit").textContent = `Resumen ${t ? "del turno " + t : "del día"} · ${DIAS_L[f.getDay()]} ${f.getDate()} de ${MESES[f.getMonth()]}`;
  $("rs-sub").textContent = `${t ? TURNOS[t][0] + " a " + TURNOS[t][1] : "Día de producción, 07:00 a 07:00"} · ${estado}${estado === "en curso" ? " (hasta el último dato)" : ""} · KPI Conveyor · Paint Line y GAT`;
  $("rs-gen").textContent = "Generado " + new Date(X.hecho).toLocaleString(LOC, { day: "2-digit", month: "2-digit", hour: "2-digit", minute: "2-digit", hour12: false });
  $("rs-estado").textContent = `${NOMBRE_T(t)} · ${estado}`;
  document.querySelectorAll("#rs-turnos [data-t]").forEach((b) => b.setAttribute("aria-pressed", String(+b.dataset.t === t)));
  $("rs-dia").value = dia;
  const atn = [], B = [];
  const nombreAnt = t === 0 ? "el día anterior" : "el turno anterior";

  // --- Conveyor
  if (X.conv) {
    if (X.conv.error) B.push(`<div class="rs-blq"><h3>Conveyor</h3>${err(X.conv, "Paros")}</div>`);
    else {
      const { r, larga } = X.conv.ok, P = X.prod?.ok;
      const disp = r?.disponibilidad;
      if (esNum(disp) && disp < 90) atn.push(`Disponibilidad del conveyor ${num(disp, 1)} %`);
      if (larga && larga.minutos >= 10) atn.push(`Falla del conveyor de ${minTxt(larga.minutos)} a las ${larga.inicio.slice(11, 16)}`);
      B.push(`<div class="rs-blq"><h3>${ir("paros", "Conveyor")} ${esNum(disp) ? pill(`Disponibilidad ${num(disp, 1)} %`, disp < 90 ? "r" : disp < 95 ? "a" : "") : ""}</h3>
        <div class="rs-k">${k(r ? minTxt(r.min_falla) : "–", `en falla · ${r?.fallas ?? "–"} falla${r?.fallas === 1 ? "" : "s"}`)}${P ? k(n0(P.piezas), "piezas") + k(dinero(P.costo_por_pieza), "por pieza") + k(P.djs ?? n0(P.carritos), P.djs != null ? "DJs del día" : "carritos") : k(r ? minTxt(r.min_horno) : "–", "motor 4 (horno) parado")}</div>
        <ul>${larga ? `<li>Falla más larga: ${minTxt(larga.minutos)} a las ${esc(larga.inicio.slice(11, 16))}</li>` : r ? "<li>Sin fallas</li>" : "<li>Sin datos del turno</li>"}
        ${P && esNum(P.pct_vacios) ? `<li>Carritos ${n0(P.carritos)} · vacíos ${num(P.pct_vacios, 1)} % · sin job ${num(P.pct_sin_job, 1)} %</li>` : ""}
        ${r && r.min_horno > 0 && P ? `<li>Motor 4 (horno) parado ${minTxt(r.min_horno)}</li>` : ""}${X.prod?.error ? `<li class="rs-err">Producción: ${esc(X.prod.error)}</li>` : ""}</ul></div>`);
      // --- Estaciones
      const { c, d } = X.conv.ok;
      const fila = (nom, e) => { const sube = esNum(e.ciclo) && esNum(e.cicloAnt) && e.cicloAnt > 0 && e.ciclo > e.cicloAnt * 1.1;
        if (sube) atn.push(`${nom} tardó ${num(100 * (e.ciclo / e.cicloAnt - 1), 0)} % más por carrito que ${nombreAnt}`);
        return `<tr><td><b>${nom}</b></td><td class="num">${esNum(e.uso) ? num(e.uso, 1) + " %" : "–"}</td><td class="num">${minTxt(e.inactiva)}</td>
          <td class="num"><b>${esNum(e.ciclo) ? num(e.ciclo, 1) + " min" : "–"}</b><span class="sub ${sube ? "rs-amb" : ""}">${esNum(e.cicloAnt) ? `${t ? "turno" : "día"} anterior ${num(e.cicloAnt, 1)}${sube ? " ▲" : ""}` : ""}</span></td>
          <td class="num">${esNum(e.porHora) ? num(e.porHora, 1) : "–"}</td></tr>`; };
      B.push(`<div class="rs-blq"><h3>${ir("estaciones", "Estaciones de carga y descarga")} ${esNum(c.uso) ? pill(`Uso ${num(c.uso, 0)} % · ${num(d.uso, 0)} %`) : ""}</h3>
        <table class="rs-t"><thead><tr><th></th><th class="num">Uso</th><th class="num">Inactiva con la línea operando</th><th class="num">Ciclo promedio<span class="sub">tiempo activo por carrito</span></th><th class="num">Carritos por hora<span class="sub">con la máquina encendida</span></th></tr></thead>
        <tbody>${fila("Carga", c)}${fila("Descarga", d)}</tbody></table></div>`);
    }
  }
  // --- Motores
  if (X.mot) {
    if (X.mot.error) B.push(`<div class="rs-blq"><h3>Motores</h3>${err(X.mot, "Tendencias")}</div>`);
    else {
      const { lista, prox } = X.mot.ok, at = lista.filter((m) => m.urg <= 4);
      for (const m of at.filter((x) => x.urg <= 1)) atn.push(`${m.t} ${m.enRojo ? "ya está en rojo" : `llega a rojo en ~${Math.round(m.dRojo)} días`}`);
      const li = at.slice(0, 4).map((m) => `<li><b>${esc(m.t)}:</b> ${m.ult ? num(m.ult.v, 2) + " A" : "–"}${m.enRojo ? ", en rojo" : m.enAm ? ", en amarillo" : ""}${esNum(m.dRojo) && !m.enRojo ? ` · rojo en ~${Math.round(m.dRojo)} días` : ""}${!m.enAm && esNum(m.dAm) ? ` · amarillo en ~${Math.round(m.dAm)} días` : ""}${esNum(m.semana) ? ` · sube +${num(m.semana, 2)} A/sem` : ""}</li>`);
      if (!li.length) li.push(`<li>Ningún motor en amarillo ni llegando a rojo en 30 días</li>`);
      if (prox) { const v = prox.faltan <= 0; if (v) atn.push(`Mantenimiento vencido: ${prox.tipo} (${prox.motor})`);
        li.push(`<li>Próximo mantenimiento: ${esc(prox.tipo)} (${esc(prox.motor)}) ${v ? `<b class="rs-rojo">vencido hace ${num(-prox.faltan, 0)} h</b>` : `en ${num(prox.faltan, 0)} h${prox.fecha ? ` (≈ ${diaCorto(prox.fecha)})` : ""}`}</li>`); }
      B.push(`<div class="rs-blq"><h3>${ir("tendmaq", "Motores")} ${at.length ? pill(`${at.length} en atención`, at.some((m) => m.urg <= 1) ? "r" : "a") : pill("Sin alertas")}</h3><ul>${li.join("")}</ul>
        <p class="nota">Predicción de Tendencias con los 30 días que terminan el ${diaCorto(X.dia)}.</p></div>`);
    }
  }
  // --- Hornos (GAT)
  if (X.H.length) {
    const partes = [], ks = [], li = [];
    let fueraN = 0;
    X.H.forEach((h, i) => {
      if (h.error) { li.push(`<li class="rs-err">${esc((config.maquinasHornos || []).filter((m) => puede(m.clave))[i]?.nombre)}: ${esc(h.error)}</li>`); return; }
      const { m, temp, arr } = h.ok, nom = m.pestana || m.nombre, u = temp?.unidad || arr?.unidad || "°";
      if (temp && esNum(temp.pv)) ks.push(k(`${num(temp.pv, 1)}${u}`, `${esc(nom)} promedio · SP ${num(temp.sp, 0)}${u}`));
      for (const z of temp?.fuera || []) if (z.min >= 10) { fueraN++; atn.push(`${nom} zona ${z.n} estuvo ${minTxt(z.min)} fuera de ±${num(temp.tol, 0)}${u}`); li.push(`<li>${esc(nom)} zona ${z.n}: ${minTxt(z.min)} fuera de ±${num(temp.tol, 0)}${u} con su quemador activo</li>`); }
      for (const a of arr?.lista || []) {
        const lento = a.estado === "ok" && esNum(arr.velProm) && arr.n30 >= 3 && a.vel < arr.velProm * 0.9;
        if (a.estado === "ok") { ks.push(k(minTxt(a.min), `arranque de ${esc(nom)} · ${hhmm(a.t0)}`));
          li.push(`<li>Arranque de ${esc(nom)} a las ${hhmm(a.t0)}: ${minTxt(a.min)} hasta el set point · ${num(a.vel, 1)} ${u}/min${lento ? ` <b class="rs-amb">(más lento que el promedio de 30 días, ${num(arr.velProm, 1)})</b>` : ""}${a.zonasSinLlegar?.length ? ` · zona ${a.zonasSinLlegar.join(", ")} no llegó` : ""}</li>`);
          if (lento) atn.push(`El arranque de ${nom} fue más lento que el promedio de 30 días`); }
        else if (a.estado !== "tibio") { li.push(`<li>Arranque de ${esc(nom)} a las ${hhmm(a.t0)}: ${a.estado === "apagado" ? "se apagó antes de llegar" : "no llegó al set point en 3 h"}</li>`); atn.push(`${nom}: arranque que no llegó al set point`); }
      }
      if (temp && !temp.fuera.some((z) => z.min >= 10)) li.push(`<li>${esc(nom)}: todas las zonas dentro de ±${num(temp.tol, 0)}${u}</li>`);
      if (!temp && m.zonas > 0) li.push(`<li>${esc(nom)}: la temperatura solo se guarda 7 días para el resumen</li>`);
      const g = X.gas?.ok?.[m.clave] || X.gas?.ok?.[String(nom).toLowerCase()];
      if (g) ks.push(k(`${num(g.m3, 0)} m³`, `gas ${esc(nom)}${g.conCosto ? " · " + dinero(g.costo) : ""}`));
      partes.push(nom);
    });
    const grupo = (config.maquinasHornos || []).find((m) => puede(m.clave))?.grupo || "Hornos";
    const tabTend = "tend-" + ((config.maquinasHornos || []).find((m) => puede(m.clave))?.grupoClave || (config.maquinasHornos || []).find((m) => puede(m.clave))?.clave);
    B.push(`<div class="rs-blq"><h3>${ir(tabTend, `Hornos (${esc(grupo)})`)} ${fueraN ? pill(`${fueraN} zona${fueraN === 1 ? "" : "s"} fuera`, "r") : pill("Dentro de tolerancia")}</h3>
      ${ks.length ? `<div class="rs-k">${ks.slice(0, 4).join("")}</div>` : ""}<ul>${li.join("") || "<li>Sin datos de los hornos en el turno</li>"}</ul></div>`);
  }
  // --- Groover
  X.G.forEach((g, i) => {
    const m0 = (config.maquinasFocos || []).filter((m) => puede(m.clave))[i];
    if (g.error) { B.push(`<div class="rs-blq"><h3>${esc(m0?.nombre)}</h3>${err(g, "sus estados")}</div>`); return; }
    if (!g.ok?.r) { B.push(`<div class="rs-blq"><h3>${ir(m0.clave, esc(m0.nombre))}</h3><ul><li>Sin datos del turno</li></ul></div>`); return; }
    const { m, r, coinc, apag } = g.ok, s = r.seg, T = Object.values(s).reduce((a, b) => a + b, 0), pr = T ? (100 * s.run) / T : null;
    if (r.veces.falla >= 3) atn.push(`${m.nombre}: ${r.veces.falla} fallas${r.fallaMaxSeg ? ` (la más larga ${minTxt(r.fallaMaxSeg / 60)})` : ""}`);
    else if (r.fallaMaxSeg >= 600) atn.push(`${m.nombre}: falla de ${minTxt(r.fallaMaxSeg / 60)}`);
    B.push(`<div class="rs-blq"><h3>${ir(m.clave, esc(m.nombre))} ${esNum(pr) ? pill(`Corriendo ${num(pr, 0)} %`, pr < 50 ? "a" : "") : ""}</h3>
      <div class="rs-k">${k(minTxt(s.run / 60), "corriendo")}${k(minTxt(s.uso / 60), "sin uso")}${k(minTxt(s.falla / 60), `en falla · ${r.veces.falla}`)}${k(minTxt((apag ?? s.setup) / 60), apag != null ? "apagada (lógica)" : "set up")}</div>
      <ul>${r.fallaMaxSeg ? `<li>Falla más larga: ${minTxt(r.fallaMaxSeg / 60)}</li>` : "<li>Sin fallas</li>"}${s.sin ? `<li>Sin dato ${minTxt(s.sin / 60)}</li>` : ""}${esNum(coinc) ? `<li>Lógica vs focos (día): ${num(coinc, 0)} % igual</li>` : ""}</ul></div>`);
  });

  $("rs-atn").innerHTML = atn.length ? `<b>Para atender:</b> ${atn.map(esc).join(" · ")}` : "<b>Para atender:</b> nada fuera de lo normal en lo que puedes ver.";
  $("rs-atn").className = "rs-atn" + (atn.length ? "" : " ok");
  $("rs-blqs").innerHTML = B.join("") || `<p class="nota">Tu liga no incluye ninguna máquina para el resumen.</p>`;
  $("rs-pie").textContent = `Turnos: 1 = 07:00–16:30 · 2 = 16:30–01:00 · 3 = 01:00–07:00. Cada título lleva a su pestaña. ${estado === "en curso" ? "El turno sigue: los números son hasta el último dato." : ""}`;
  document.querySelectorAll("#rs-blqs [data-ir]").forEach((b) => (b.onclick = () => window.entrarMaquina(b.dataset.ir, true)));
  $("rs-hoja").classList.remove("rs-cargando");
  S.atn = { dia, t, n: atn.length, txt: atn.slice(0, 3), t0: Date.now() };
  window.pintarMenuResumen?.();
}

// ---------- PDF (la hoja como imagen, carta vertical)
const cargarScript = (src) => new Promise((ok, mal) => { if (document.querySelector(`script[src="${src}"]`)) return ok(); const s = document.createElement("script"); s.src = src; s.onload = ok; s.onerror = () => mal(new Error("no se pudo cargar " + src)); document.head.append(s); });
async function pdf() {
  const b = $("rs-pdf"), msg = $("rs-msg"); b.disabled = true; msg.textContent = "Armando el PDF…";
  try {
    await cargarScript("lib/html2canvas.min.js"); await cargarScript("lib/jspdf.umd.min.js");
    // html2canvas no entiende color-mix(): en la copia para el PDF se usan colores fijos (y siempre en claro)
    const hoja = $("rs-hoja"), c = await window.html2canvas(hoja, { scale: 2, backgroundColor: "#ffffff", logging: false,
      onclone: (doc) => { doc.documentElement.setAttribute("data-theme", "light"); doc.getElementById("rs-hoja")?.classList.add("rs-pdf"); } });
    const hz = c.width > c.height * 1.1;                                  // hoja ancha: carta horizontal
    const { jsPDF } = window.jspdf, P = new jsPDF({ orientation: hz ? "landscape" : "portrait", unit: "in", format: "letter", compress: true });
    const W = hz ? 11 : 8.5, H = hz ? 8.5 : 11, m = 0.35, r = Math.min((W - 2 * m) / c.width, (H - 2 * m - 0.25) / c.height);
    P.addImage(c.toDataURL("image/jpeg", 0.92), "JPEG", (W - c.width * r) / 2, m, c.width * r, c.height * r);
    P.setFontSize(7); P.setTextColor(120); P.text("KPI Conveyor · Resumen del turno", m, H - m);
    const nombre = `Resumen_${S.dia}_${S.t ? "turno" + S.t : "dia"}`;
    P.setProperties({ title: nombre, creator: "KPI Conveyor" }); P.save(nombre + ".pdf");
    msg.textContent = `Listo: ${nombre}.pdf`;
  } catch (x) { console.error(x); msg.textContent = "No se pudo armar el PDF: " + (x.message || x); }
  finally { b.disabled = false; setTimeout(() => (msg.textContent = ""), 12000); }
}

// ---------- controles
function escoger(dia, t) { S.dia = dia; S.t = t; cargar(); }
document.querySelectorAll("#rs-turnos [data-t]").forEach((b) => (b.onclick = () => escoger(S.dia, +b.dataset.t)));
$("rs-dia").onchange = () => { if ($("rs-dia").value) escoger($("rs-dia").value, S.t); };
$("rs-prev").onclick = () => { const [d, t] = S.t === 0 ? [sumarDias(S.dia, -1), 0] : anterior(S.dia, S.t); escoger(d, t); };
$("rs-next").onclick = () => { const [d, t] = S.t === 0 ? [sumarDias(S.dia, 1), 0] : S.t === 3 ? [sumarDias(S.dia, 1), 1] : [S.dia, S.t + 1]; escoger(d, t); };
$("rs-ahora").onclick = () => { const a = ahoraProd(); escoger(a.dia, a.t); };
$("rs-pdf").onclick = pdf;

// ---------- tarjeta del menú de máquinas
window.pintarMenuResumen = () => {
  const grid = $("maq-grid"); let c = $("maq-resumen");
  if (!puede("resumen")) { c?.remove(); return; }
  if (!c) {
    c = document.createElement("a"); c.className = "maq-card"; c.id = "maq-resumen";
    c.innerHTML = `<div class="maq-card-cab"><div><h2>Resumen del turno</h2><div class="nota">Lo importante de todas tus máquinas, por turno o por día</div></div>
      <span class="pill gris"><span class="d"></span><span data-v="t">…</span></span></div>
      <div class="rs-card-atn" data-v="atn"></div>
      <dl class="maq-secc"><dt>Turnos</dt><dd>1 = 07:00–16:30 · 2 = 16:30–01:00 · 3 = 01:00–07:00 · Día completo · PDF</dd></dl>
      <span class="btn maq-entrar">Entrar →</span>`;
    c.onclick = (e) => { e.preventDefault(); window.entrarMaquina("resumen", true); };
    grid.prepend(c);
  }
  c.href = hashDePestana("resumen", false);
  const a = ahoraProd(), at = S.atn;
  c.querySelector("[data-v=t]").textContent = `Turno ${a.t} en curso`;
  const box = c.querySelector("[data-v=atn]");
  if (at && at.dia === a.dia && at.t === a.t && Date.now() - at.t0 < 15 * 60_000) {
    box.className = "rs-card-atn" + (at.n ? "" : " ok");
    box.innerHTML = at.n ? `<b>${at.n} para atender:</b> ${at.txt.map(esc).join(" · ")}${at.n > 3 ? "…" : ""}` : "<b>Nada para atender</b> en el turno.";
  } else { box.className = "rs-card-atn gris"; box.textContent = "Entra para ver lo que hay que atender en el turno."; }
};

// ---------- abrir (lo llama app.js)
let iniciado = false;
window.mostrarResumen = () => {
  $("maq-nombre").textContent = "Resumen del turno";
  $("maq-sub").textContent = "Lo importante de todas las máquinas";
  if (!S.dia) { const a = ahoraProd(); S.dia = a.dia; S.t = a.t; }
  $("rs-dia").max = ahoraProd().dia;
  if (!S.datos || S.datos.dia !== S.dia || S.datos.t !== S.t || Date.now() - S.datos.hecho > 120_000) cargar(); else pintar();
  if (!iniciado) {
    iniciado = true;
    setInterval(() => { if (!document.hidden && document.body.classList.contains("en-resumen") && Date.now() < S.datos?.fin + 15 * 60_000) cargar(); }, 5 * 60_000);
  }
};
})();
