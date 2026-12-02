/* Pestaña Ubicación – dónde está cada carrito ahora. Solo pide datos a /api/ubicacion y los dibuja.
   Va en su propio bloque para no chocar con los nombres de app.js (usa $, pedir, n0, config de app.js). */
(() => {
"use strict";

let datos = null;            // última respuesta de /api/ubicacion
let ultimaCarga = 0;         // ms
let seleccionado = null;     // número del carrito con el cuadro de detalle abierto
let primeraBusqueda = true;
const SEG_POR_DEFECTO = 5;

let verVacias = true;
try { verVacias = localStorage.getItem("kpi-ub-vacias") !== "0"; } catch { /* sin almacenamiento */ }
$("ub-vacias").checked = verVacias;

const el = (tag, clase, texto) => { const e = document.createElement(tag); if (clase) e.className = clase; if (texto != null) e.textContent = texto; return e; };
const enMenu = () => document.body.classList.contains("en-menu");
const visible = () => !document.hidden && !$("tab-ubicacion").hidden && !enMenu();
const segTxt = (s) => (!esNum(s) ? "–" : s < 60 ? `hace ${s} s` : s < 3600 ? `hace ${Math.floor(s / 60)} min` : `hace ${duracion(Math.floor(s / 60))}`);
const horaSeg = (ts) => (ts ? ts.slice(11, 19) : "–");
const fechaHora = (ts) => (ts ? `${ts.slice(8, 10)}/${ts.slice(5, 7)} ${ts.slice(11, 19)}` : "–");

// ---------- datos
async function cargar() {
  ultimaCarga = Date.now();
  try {
    const r = await pedir("/api/ubicacion");
    datos = r;
    $("ub-error").hidden = true;
    const car = r.datos?.carritos || [];
    if (window.RESUMEN) { RESUMEN.activos = car.length; RESUMEN.djsDia = r.datos?.djs_dia ?? RESUMEN.djsDia; }
    if (enMenu() && window.pintarMenu) window.pintarMenu();
    if (!enMenu()) pintar();
  } catch (e) {
    $("ub-error").hidden = false;
    $("ub-error").textContent = "No se pudo leer la ubicación de los carritos: " + e.message;
  }
}

// ---------- dibujo
function zonas() {
  const D = datos.datos || {}, porLoc = new Map();
  for (const l of datos.locaciones || []) porLoc.set(l.numero, { loc: l.numero, nombre: l.nombre || "", carga: !!l.carga, conocida: true, c: [] });
  for (const c of D.carritos || []) {
    if (!porLoc.has(c.loc)) porLoc.set(c.loc, { loc: c.loc, nombre: "", carga: false, conocida: false, c: [] });
    porLoc.get(c.loc).c.push(c);
  }
  return [...porLoc.values()].sort((a, b) => a.loc - b.loc);
}

function busqueda() {
  const dj = $("ub-buscar-dj").value.trim().toLowerCase();
  const cars = $("ub-buscar-car").value.split(/[\s,;]+/).map((x) => x.trim()).filter(Boolean);
  return {
    dj, cars,
    coincideDj: (c) => !!dj && [c.job, c.dwg, c.item].some((v) => v && String(v).toLowerCase().includes(dj)),
    coincideCar: (c) => cars.length > 0 && cars.includes(String(c.n)),
  };
}

function pintar() {
  if (!datos) return;
  const D = datos.datos || {}, car = D.carritos || [];
  const seg = datos.refrescoSeg || SEG_POR_DEFECTO;
  $("ub-nota").textContent = `Dónde está cada carrito ahora mismo · se actualiza cada ${seg} s · solo carritos ACTIVO con locación.`;
  $("ub-nombres-abrir").hidden = !config.perfil?.admin;

  // tarjetas de arriba
  const mat = car.filter((c) => c.tipo === "mat").length, pas = car.filter((c) => c.tipo === "pass").length;
  const conCarritos = new Set(car.map((c) => c.loc)).size;
  poner("ub-total", n0(car.length)); $("ub-total-sub").textContent = `en ${n0(conCarritos)} locaci${conCarritos === 1 ? "ón" : "ones"}`;
  poner("ub-mat", n0(mat)); $("ub-mat-sub").textContent = car.length ? `${Math.round((100 * mat) / car.length)} % de los carritos` : "";
  poner("ub-pass", n0(pas));
  poner("ub-sinjob", n0(car.length - mat - pas));
  poner("ub-djs", n0(D.djs_turno));
  const cons = D.consolidadas_turno || 0;
  $("ub-djs-sub").textContent = `Turno ${D.turno ?? "–"} desde las ${D.turno_desde ?? "–"}` + (cons ? ` · ${cons} consolidada${cons === 1 ? "" : "s"}` : "") +
    ` · ${n0(D.djs_dia)} en el día`;
  const viejo = esNum(D.seg_ultima) && D.seg_ultima > 120;
  poner("ub-ult", segTxt(D.seg_ultima), viejo ? "mal" : "");
  $("ub-ult-sub").textContent = viejo ? `${fechaHora(D.ultima)} · el monitor de carritos no está actualizando` : horaSeg(D.ultima);

  // tarjetas por locación
  const B = busqueda();
  let hitsDj = 0, hitsCar = 0, primerHit = null;
  const grid = $("ub-grid");
  const lista = zonas().filter((z) => z.c.length || verVacias);
  const frag = document.createDocumentFragment();
  for (const z of lista) {
    const t = el("div", "loc" + (z.c.length ? "" : " vacia")); t.dataset.loc = z.loc;
    const cab = el("div", "loc-cab"), izq = el("div"), der = el("div");
    const num = el("div", "loc-num", `Locación ${z.loc}`);
    if (z.carga) num.append(el("span", "etq", "carga"));
    izq.append(num, el("div", "loc-nom" + (z.nombre ? "" : " sin"), z.nombre ? z.nombre.replace(/\//g, "/\u200B") : "Sin nombre"));   // se puede cortar después de "/"
    const m = z.c.filter((c) => c.tipo === "mat").length;
    der.append(el("div", "loc-cant", n0(z.c.length)), el("div", "loc-sub", z.c.length ? `${m} con material` : ""));
    cab.append(izq, der); t.append(cab);
    if (z.c.length) {
      const chips = el("div", "chips");
      for (const c of z.c) {
        const hDj = B.coincideDj(c), hCar = B.coincideCar(c);
        if (hDj) hitsDj++; if (hCar) hitsCar++;
        const b = el("button", "chip" + (c.tipo === "mat" ? " mat" : c.tipo === "sinjob" ? " sinjob" : "") +
                               (hDj || hCar ? " hit" : "") + (c.n === seleccionado ? " sel" : ""), String(c.n));
        b.type = "button"; b.dataset.n = c.n;
        b.title = `Carrito ${c.n} · ${c.tipo === "pass" ? "PASS (vacío)" : c.tipo === "sinjob" ? "sin job" : `DJ ${c.job}`}` + (c.dwg ? ` · dibujo ${c.dwg}` : "");
        b.setAttribute("aria-label", b.title);
        if ((hDj || hCar) && !primerHit) primerHit = b;
        if (hDj || hCar) t.classList.add("con-hit");
        chips.append(b);
      }
      t.append(chips);
    } else t.append(el("div", "loc-vacia", "Sin carritos"));
    frag.append(t);
  }
  grid.replaceChildren(frag);
  if (!lista.length) grid.append(el("div", "panel ub-vacio", "No hay carritos activos con locación en este momento."));
  $("ub-cnt-dj").textContent = B.dj ? `${hitsDj} encontrado${hitsDj === 1 ? "" : "s"}` : "";
  $("ub-cnt-car").textContent = B.cars.length ? `${hitsCar} encontrado${hitsCar === 1 ? "" : "s"}` : "";
  pintarDetalle();
  return primerHit;
}

// ---------- cuadro de detalle de un carrito
function cerrarDetalle() { seleccionado = null; $("ub-pop")?.remove(); document.querySelectorAll("#ub-grid .chip.sel").forEach((c) => c.classList.remove("sel")); }
function pintarDetalle() {
  $("ub-pop")?.remove();
  if (seleccionado == null || !datos) return;
  const c = (datos.datos?.carritos || []).find((x) => x.n === seleccionado);
  const chip = document.querySelector(`#ub-grid .chip[data-n="${seleccionado}"]`);
  if (!c || !chip) { seleccionado = null; return; }                 // ya no está activo
  const tarjeta = chip.closest(".loc"), z = zonas().find((x) => x.loc === c.loc);
  const pop = el("div", "ub-pop"); pop.id = "ub-pop"; pop.setAttribute("role", "dialog");
  const h = el("h4", null, `Carrito ${c.n}`), x = el("button", null, "×"); x.type = "button"; x.title = "Cerrar"; x.onclick = cerrarDetalle;
  h.append(x); pop.append(h);
  const dl = el("dl");
  const fila = (k, v) => dl.append(el("dt", null, k), el("dd", null, v));
  fila("Locación", `${c.loc}${z?.nombre ? " · " + z.nombre : ""}`);
  fila("DJ / Job", c.tipo === "sinjob" ? "— (sin job)" : c.job);
  fila("Dibujo", c.dwg ? c.dwg + (c.rev ? ` rev ${c.rev}` : "") : "–");
  fila("Item", c.item || "–");
  fila("Piezas", esNum(c.qty) && c.qty > 0 ? n0(c.qty) : "–");
  fila("Última lectura", `${horaSeg(c.ult)} (${segTxt(c.seg)})`);
  pop.append(dl);
  tarjeta.append(pop);
  // debajo del carrito; si no cabe a la derecha, se recorre
  const rt = tarjeta.getBoundingClientRect(), rc = chip.getBoundingClientRect();
  pop.style.top = (rc.bottom - rt.top + 6) + "px";
  let izq = rc.left - rt.left;
  const ancho = pop.offsetWidth, maxDer = document.documentElement.clientWidth - 12;
  if (rt.left + izq + ancho > maxDer) izq = Math.max(maxDer - ancho - rt.left, -rt.left + 12);
  pop.style.left = izq + "px";
}
$("ub-grid").addEventListener("click", (e) => {
  const chip = e.target.closest(".chip");
  if (!chip) return;
  const n = Number(chip.dataset.n);
  if (seleccionado === n) { cerrarDetalle(); return; }
  document.querySelectorAll("#ub-grid .chip.sel").forEach((c) => c.classList.remove("sel"));
  seleccionado = n; chip.classList.add("sel"); pintarDetalle();
});
document.addEventListener("click", (e) => {
  if (seleccionado != null && !e.target.closest("#ub-pop") && !e.target.closest("#ub-grid .chip")) cerrarDetalle();
});
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && seleccionado != null) cerrarDetalle(); });

// ---------- buscadores y casilla
let espera = null;
function alBuscar() {
  clearTimeout(espera);
  espera = setTimeout(() => {
    const hit = pintar();
    if (hit) hit.scrollIntoView({ behavior: primeraBusqueda ? "auto" : "smooth", block: "center" });
    primeraBusqueda = false;
  }, 200);
}
$("ub-buscar-dj").addEventListener("input", alBuscar);
$("ub-buscar-car").addEventListener("input", alBuscar);
$("ub-vacias").onchange = () => {
  verVacias = $("ub-vacias").checked;
  try { localStorage.setItem("kpi-ub-vacias", verVacias ? "1" : "0"); } catch { /* sin almacenamiento */ }
  pintar();
};

// ---------- nombres de locaciones (solo en la compu de la página)
let edicion = null;
function pintarNombres() {
  const tb = $("ub-nt-filas"); tb.replaceChildren();
  edicion.forEach((l, i) => {
    const tr = document.createElement("tr");
    const n = document.createElement("input"); n.type = "number"; n.min = 0; n.max = 99999; n.value = l.numero ?? "";
    n.setAttribute("aria-label", "Número de locación"); n.oninput = () => (l.numero = n.value === "" ? null : Number(n.value));
    const t = document.createElement("input"); t.type = "text"; t.maxLength = 60; t.value = l.nombre || ""; t.placeholder = "Sin nombre";
    t.setAttribute("aria-label", "Nombre"); t.oninput = () => (l.nombre = t.value);
    const k = document.createElement("input"); k.type = "checkbox"; k.checked = !!l.carga; k.setAttribute("aria-label", "De carga");
    k.onchange = () => (l.carga = k.checked);
    const q = el("button", "btn-sec", "Quitar"); q.type = "button"; q.onclick = () => { edicion.splice(i, 1); pintarNombres(); };
    const c1 = el("td"), c2 = el("td"), c3 = el("td", "c"), c4 = el("td");
    c1.append(n); c2.append(t); c3.append(k); c4.append(q); tr.append(c1, c2, c3, c4); tb.append(tr);
  });
}
$("ub-nombres-abrir").onclick = () => {
  if (!$("ub-nombres").hidden) { $("ub-nombres").hidden = true; return; }
  const conocidas = new Set((datos?.locaciones || []).map((l) => l.numero));
  edicion = (datos?.locaciones || []).map((l) => ({ ...l }));
  for (const c of datos?.datos?.carritos || [])               // las que tienen carritos y no están en la lista
    if (!conocidas.has(c.loc)) { conocidas.add(c.loc); edicion.push({ numero: c.loc, nombre: "", carga: false }); }
  edicion.sort((a, b) => a.numero - b.numero);
  $("ub-nt-clave-caja").hidden = !config.requiereClave; $("ub-nt-clave").value = "";
  $("ub-nt-msg").textContent = ""; $("ub-nt-msg").className = "nota";
  pintarNombres(); $("ub-nombres").hidden = false;
};
$("ub-nt-agregar").onclick = () => { edicion.push({ numero: null, nombre: "", carga: false }); pintarNombres(); $("ub-nt-filas").lastElementChild?.querySelector("input")?.focus(); };
$("ub-nt-cerrar").onclick = () => { $("ub-nombres").hidden = true; };
$("ub-nt-guardar").onclick = async () => {
  const b = $("ub-nt-guardar"), msg = $("ub-nt-msg");
  const lista = edicion.filter((l) => l.numero !== null && l.numero !== "" && !isNaN(l.numero));
  b.disabled = true;
  try {
    const r = await fetch("/api/locaciones", { method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ locaciones: lista.map((l) => ({ numero: Math.trunc(l.numero), nombre: l.nombre || "", carga: !!l.carga })),
                             clave: $("ub-nt-clave").value }) });
    const d = await r.json().catch(() => ({}));
    if (!r.ok) throw new Error(d.error || `Error ${r.status}`);
    if (datos) datos.locaciones = d.locaciones;
    edicion = d.locaciones.map((l) => ({ ...l })); pintarNombres(); pintar();
    msg.textContent = "Guardado. Ya lo ven todos."; msg.className = "nota";
  } catch (e) { msg.textContent = e.message; msg.className = "nota error-texto"; }
  finally { b.disabled = false; }
};

// ---------- arranque y refresco: cada N s mientras se ve la pestaña; cada 30 s en el menú (para la tarjeta)
let iniciado = false;
function iniciar() {
  if (iniciado) return;
  iniciado = true;
  setInterval(() => {
    if (visible()) cargar();
    else if (enMenu() && !document.hidden && Date.now() - ultimaCarga >= 30_000) cargar();
  }, (datos?.refrescoSeg || config.ubicacionSeg || SEG_POR_DEFECTO) * 1000);
  document.addEventListener("visibilitychange", () => { if (visible()) cargar(); });
}
window.mostrarUbicacion = () => {
  if (datos) pintar();
  if (!datos || Date.now() - ultimaCarga > 2000) cargar();
  iniciar();
};
window.resumenUbicacion = () => {
  if (Date.now() - ultimaCarga > 5000) cargar();
  iniciar();
};
})();
