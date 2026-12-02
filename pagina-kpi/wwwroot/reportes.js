/* Mantenimiento > Phoenix > Reportes: justificación de mantenimiento de los motores.
   Pide /api/tendencias del periodo y /api/bitacora, calcula todo con los MISMOS cálculos de la pestaña Tendencias
   (window.TendCalc, de tendencias.js) y abre reporte.html en una pestaña nueva, que lo dibuja listo para guardar como PDF.
   No cambia nada del servidor. Va en su propio bloque para no chocar con los nombres de app.js. */
(() => {
"use strict";

const $ = (id) => document.getElementById(id);
const MAX_DIAS = 92, MIN_DIAS = 3;            // lo que acepta /api/tendencias; con menos de 3 días no hay recta
const p2 = (x) => String(x).padStart(2, "0");
const isoF = (f) => `${f.getFullYear()}-${p2(f.getMonth() + 1)}-${p2(f.getDate())}`;
const aFecha = (s) => { const [y, m, d] = s.split("-").map(Number); return new Date(y, m - 1, d); };
const sumar = (s, n) => { const f = aFecha(s); f.setDate(f.getDate() + n); return isoF(f); };
const ayer = () => { const f = new Date(); f.setDate(f.getDate() - 1); return isoF(f); };
const diasEntre = (a, b) => Math.round((aFecha(b) - aFecha(a)) / 864e5) + 1;

const st = { p: "30", desde: null, hasta: null, motores: null, elegidos: new Set(), cargandoLista: false };

// ---------- periodo
function calcular(p) {
  const h = ayer(), hoy = new Date();
  if (p === "7") return [sumar(h, -6), h];
  if (p === "30") return [sumar(h, -29), h];
  if (p === "mes-pasado") { const a = new Date(hoy.getFullYear(), hoy.getMonth() - 1, 1), b = new Date(hoy.getFullYear(), hoy.getMonth(), 0); return [isoF(a), isoF(b)]; }
  if (p === "este-mes") { const a = isoF(new Date(hoy.getFullYear(), hoy.getMonth(), 1)); return a <= h ? [a, h] : calcular("mes-pasado"); }
  return [st.desde, st.hasta];
}
function validar() {
  const d = st.desde, h = st.hasta;
  if (!d || !h) return "Escoge «Desde» y «Hasta».";
  const n = diasEntre(d, h);
  if (n < 1) return "«Desde» debe ser antes de «Hasta».";
  if (h > isoF(new Date())) return "«Hasta» no puede ser después de hoy.";
  if (n < MIN_DIAS) return `Escoge al menos ${MIN_DIAS} días.`;
  if (n > MAX_DIAS) return `El periodo es de ${n} días: el máximo es ${MAX_DIAS}.`;
  return null;
}
function pintarPeriodo() {
  for (const b of document.querySelectorAll("#rp-per button")) b.classList.toggle("on", b.dataset.p === st.p);
  $("rp-desde").value = st.desde || ""; $("rp-hasta").value = st.hasta || "";
  $("rp-hasta").max = isoF(new Date()); $("rp-desde").max = st.hasta || "";
  const e = validar();
  $("rp-dias").textContent = e || `${diasEntre(st.desde, st.hasta)} días · de ${MIN_DIAS} a ${MAX_DIAS}`;
  $("rp-dias").classList.toggle("error-texto", !!e);
  $("rp-generar").disabled = !!e;
}
function escoger(p) { st.p = p; if (p !== "rango") [st.desde, st.hasta] = calcular(p); pintarPeriodo(); if ($("rp-dcambio")?.checked) pintarDesdeLista(); }

// ---------- motores (para "Solo algunos")
async function cargarLista() {
  if (st.motores || st.cargandoLista) return;
  st.cargandoLista = true; $("rp-lista").textContent = "Cargando motores…";
  try {
    const h = ayer(), D = await pedir(`/api/tendencias?desde=${sumar(h, -6)}&hasta=${h}`);
    if (D.errores?.motores) throw new Error(D.errores.motores);
    st.motores = window.TendCalc.motores(D).map((d) => ({ codigo: d.motor.codigo, t: d.t }));
    pintarLista();
  } catch (e) { $("rp-lista").textContent = "No se pudo leer la lista de motores: " + e.message; }
  finally { st.cargandoLista = false; }
}
function pintarLista() {
  const caja = $("rp-lista"); caja.replaceChildren();
  for (const m of st.motores || []) {
    const l = document.createElement("label"), k = document.createElement("input");
    k.type = "checkbox"; k.checked = st.elegidos.has(m.codigo);
    k.onchange = () => { if (k.checked) st.elegidos.add(m.codigo); else st.elegidos.delete(m.codigo); };
    l.append(k, " " + m.t); caja.append(l);
  }
}
const soloAlgunos = () => document.querySelector("input[name=rp-mot]:checked")?.value === "escoger";

// ---------- «Tendencia desde un cambio»: el último cambio de cada motor o uno escogido por motor
const desdeEscoger = () => document.querySelector("input[name=rp-desde-m]:checked")?.value === "escoger";
const elegidosDesde = {};                       // codigo -> id del cambio ("" = ninguno)
const aplicaA = (c, m) => !c.anulado && (c.motores.includes("*") || c.motores.includes(m));
/** Cambios de un motor dentro del periodo y antes del último día (para que haya días después). */
function cambiosEnPeriodo(B, codigo, desde, hasta) {
  const dp = window.TendCalc.diaProd;
  return (B?.cambios || []).filter((c) => aplicaA(c, codigo) && dp(c.fecha) >= desde && dp(c.fecha) < hasta).sort((a, b) => (a.fecha < b.fecha ? -1 : 1));
}
async function pintarDesdeLista() {
  const caja = $("rp-desde-lista");
  caja.hidden = !($("rp-dcambio").checked && desdeEscoger()); if (caja.hidden) return;
  caja.textContent = "Cargando motores y bitácora…";
  try {
    await cargarLista();
    if (!st.bit) st.bit = await pedir("/api/bitacora");
    const e = validar(); if (e) { caja.textContent = e; return; }
    caja.replaceChildren();
    for (const m of st.motores || []) {
      const lista = cambiosEnPeriodo(st.bit, m.codigo, st.desde, st.hasta);
      const l = document.createElement("span"); l.textContent = m.t;
      const sel = document.createElement("select"); sel.setAttribute("aria-label", "Cambio para " + m.t);
      sel.append(new Option("Ninguno", ""), ...lista.map((c) => new Option(`${window.TendCalc.diaProd(c.fecha).slice(8, 10)}/${window.TendCalc.diaProd(c.fecha).slice(5, 7)} · ${c.tipo}${c.motores.includes("*") ? " (toda la línea)" : ""}`, c.id)));
      sel.value = lista.some((c) => c.id === elegidosDesde[m.codigo]) ? elegidosDesde[m.codigo] : (lista.length ? lista[lista.length - 1].id : "");
      elegidosDesde[m.codigo] = sel.value;
      sel.onchange = () => { elegidosDesde[m.codigo] = sel.value; };
      sel.disabled = !lista.length;
      caja.append(l, sel);
    }
    if (!(st.motores || []).length) caja.textContent = "No hay motores.";
  } catch (x) { caja.textContent = "No se pudo leer la bitácora: " + x.message; }
}
/** Lo que necesita reporte.js para la página «Tendencia desde un cambio» de un motor. */
function armarDesde(def, D, B, desde, hasta) {
  const C = window.TendCalc, lista = cambiosEnPeriodo(B, def.motor.codigo, desde, hasta);
  const c = desdeEscoger() ? lista.find((x) => x.id === elegidosDesde[def.motor.codigo]) : lista[lista.length - 1];
  if (!c || !C.analizarDesde) return null;
  const R = C.analizarDesde(def, c, D, B);
  const corto = (tr) => ({ n: tr.n, puntos: tr.puntos, ajuste: tr.ajuste || null, m: tr.m ?? null, b: tr.b ?? null, ee: tr.ee ?? null, t: tr.t ?? null,
                           sigma: tr.sigma ?? null, promedio: tr.promedio ?? null, estado: tr.estado, final: tr.final ?? null, fueraRecta: tr.fueraRecta || [] });
  return { cambio: { id: c.id, fecha: c.fecha, tipo: c.tipo, reinicia: c.reinicia, todaLinea: c.motores.includes("*") },
           dc: R.dc, sig: R.sig, previo: R.previo, ultimo: R.ultimo, antes: corto(R.trA), desde: corto(R.trD), recien: !!R.trD.recien,
           prA: R.prA, prD: R.prD, antesTodos: R.trD.antes };
}

// ---------- generar
function mensaje(t, error) { $("rp-error").hidden = !error; $("rp-error").textContent = error ? t : ""; if (!error) $("rp-msg").textContent = t; }
async function generar() {
  const e = validar(); if (e) { mensaje(e, true); return; }
  if (soloAlgunos() && !st.elegidos.size) { mensaje("Escoge al menos un motor (o «Todos»).", true); return; }
  // La pestaña se abre ya (si se abre después de esperar los datos, el navegador la bloquea).
  window.datosReporte = null; window.errorReporte = null;
  const w = window.open("reporte.html", "_blank");
  if (!w) { mensaje("El navegador bloqueó la pestaña nueva: permite las ventanas emergentes de esta página y vuelve a intentar.", true); return; }
  mensaje("Preparando el reporte…", false); $("rp-generar").disabled = true;
  try {
    const { desde, hasta } = st;
    const quierePicos = $("rp-picos").checked || $("rp-bit").checked;
    const [D, B, P] = await Promise.all([pedir(`/api/tendencias?desde=${desde}&hasta=${hasta}`),
                                         pedir("/api/bitacora").catch(() => ({ cambios: [] })),
                                         quierePicos ? pedir(`/api/motores/picos?desde=${desde}&hasta=${hasta}`).catch((e) => ({ error: e.message })) : null]);
    if (D.errores?.motores) throw new Error(D.errores.motores);
    const C = window.TendCalc;
    let defs = C.motores(D);
    if (soloAlgunos()) defs = defs.filter((d) => st.elegidos.has(d.motor.codigo));
    if (!defs.length) throw new Error("No hay motores para ese periodo.");
    const motores = defs.map((def) => {
      const tr = C.analizar(def, D, B), pr = C.pronostico(tr, def.motor);
      return { t: def.t, codigo: def.motor.codigo, am: def.motor.amarillo, ro: def.motor.rojo, ba: def.motor.bajo, fase: def.motor.fase,
               tr, pr, recien: !!tr.recien, cambio: tr.cambio || null, antes: tr.antes || [], fueraRecta: tr.fueraRecta || [],
               todos: def.serie(D),       // todos los días del periodo (para antes / después de cada cambio)
               desde: $("rp-dcambio").checked ? armarDesde(def, D, B, desde, hasta) : null };
    });
    const codigos = new Set(defs.map((d) => d.motor.codigo));
    const cambios = (B.cambios || []).filter((c) => !c.anulado && C.diaProd(c.fecha) >= desde && C.diaProd(c.fecha) <= hasta
                                                && (c.motores.includes("*") || c.motores.some((m) => codigos.has(m))));
    const picos = P && !P.error ? armarPicos(P, defs, B, cambios) : null;
    window.datosReporte = JSON.stringify({
      desde, hasta, generado: new Date().toISOString(), equipo: config.equipo || location.hostname,
      opciones: { fichas: $("rp-fichas").checked, bitacora: $("rp-bit").checked, metodo: $("rp-metodo").checked, algunos: soloAlgunos(), picos: $("rp-picos").checked,
                  desde: $("rp-dcambio").checked, desdeModo: desdeEscoger() ? "escoger" : "ultimo" },
      minHoras: C.MIN_HORAS_MOTOR, motores, cambios, picos, picosError: P?.error || null,
    });
    mensaje("Listo: el reporte está en la pestaña nueva.", false);
  } catch (x) {
    window.errorReporte = x.message || String(x);
    mensaje("No se pudo armar el reporte: " + window.errorReporte, true);
  } finally { $("rp-generar").disabled = !!validar(); }
}

// ---------- picos y variabilidad + efecto de los cambios (mismos cálculos que la pestaña: window.PicosCalc de picos.js)
function armarPicos(P, defs, B, cambios) {
  const PC = window.PicosCalc; if (!PC) return null;
  const mm = PC.porMotor(P.dias), nombre = Object.fromEntries(defs.map((d) => [d.motor.codigo, d.t]));
  const aplica = (c, m) => !c.anulado && (c.motores.includes("*") || c.motores.includes(m));
  const cambiosDe = (m) => (B.cambios || []).filter((c) => aplica(c, m));
  const motoresP = defs.filter((d) => mm[d.motor.codigo]).map((d) => {
    const l = mm[d.motor.codigo], a = PC.analizar(l);
    return { codigo: d.motor.codigo, t: d.t, n: a.n, w: a.w ? { ma: a.w.ma, mb: a.w.mb, p: a.w.p } : null,
             tr: { m: a.tr.m ?? null, ee: a.tr.ee ?? null, t: a.tr.t ?? null, n: a.tr.n, estado: a.tr.estado, ajuste: a.tr.ajuste || null },
             pmax: a.pmax, amax: a.amax, minAmarillo: a.minAmarillo, eventos: a.eventos, arrHora: a.arrHora, segLecturas: a.segLecturas,
             dias: l.map((r) => ({ dia: r.dia, promedio: r.promedio, desviacion: r.desviacion, pico: r.pico, picoArranque: r.picoArranque, amarillo: r.amarillo, minAmarillo: r.minAmarillo })) };
  });
  const efectos = [];
  for (const c of [...cambios].sort((a, b) => (a.fecha < b.fecha ? -1 : 1))) {
    const lista = (c.motores.includes("*") ? defs.map((d) => d.motor.codigo) : c.motores).filter((m) => mm[m] && nombre[m]);
    for (const m of lista) {
      const E = PC.efecto(mm[m], c, cambiosDe(m));
      efectos.push({ cambio: { id: c.id, fecha: c.fecha, tipo: c.tipo, reinicia: c.reinicia }, codigo: m, t: nombre[m], todaLinea: c.motores.includes("*"),
        d0: E.d0, base: E.base, t0: E.t0, nA: E.a.length, nD: E.b.length,
        medidas: E.medidas.map((x) => ({ nombre: x.nombre, u: x.u, dec: x.dec, f: x.f, ver: x.ver,
          w: x.w ? { ma: x.w.ma, mb: x.w.mb, p: x.w.p } : null, s: x.s ? { salto: x.s.salto, p: x.s.p } : null, ritmo: x.ritmo || null,
          a: x.a.map((r) => ({ dia: r.dia, v: r[x.campo] })), b: x.b.map((r) => ({ dia: r.dia, v: r[x.campo] })) })) });
    }
  }
  return { motores: motoresP, efectos };
}

// ---------- arranque
let iniciado = false;
window.mostrarReportes = () => {
  if (iniciado) return; iniciado = true;
  for (const b of document.querySelectorAll("#rp-per button")) b.onclick = () => escoger(b.dataset.p);
  for (const id of ["rp-desde", "rp-hasta"])
    $(id).onchange = () => { st.p = "rango"; st.desde = $("rp-desde").value || null; st.hasta = $("rp-hasta").value || null; pintarPeriodo(); if ($("rp-dcambio").checked) pintarDesdeLista(); };
  for (const r of document.querySelectorAll("input[name=rp-mot]"))
    r.onchange = () => { $("rp-lista").hidden = !soloAlgunos(); if (soloAlgunos()) cargarLista(); };
  $("rp-generar").onclick = generar;
  $("rp-dcambio").onchange = () => { $("rp-desde-opc").hidden = !$("rp-dcambio").checked; pintarDesdeLista(); };
  for (const r of document.querySelectorAll("input[name=rp-desde-m]")) r.onchange = pintarDesdeLista;
  escoger("30");
};
})();
