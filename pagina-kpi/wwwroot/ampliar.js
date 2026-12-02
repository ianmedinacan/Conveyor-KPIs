/* VER MÁS GRANDE cualquier gráfica de la página: cada gráfica (Chart.js) de 100 px de alto o más lleva un botón ⤢
   en su esquina; al picarlo se abre en grande, con su título y sus notas, y se cierra con ✕, Esc o picando fuera.
   La copia usa los mismos datos y opciones que la original (no cambia nada de la página). Se registra como plugin
   global de Chart.js, así lo llevan también las gráficas que se crean después (cambiar de motor, de periodo...). */
(() => {
"use strict";
if (!window.Chart) return;

const MIN_ALTO = 100;          // las mini gráficas (sparklines) no llevan botón
let abierta = null;            // { chart, fondo, antes }

/** Título de la gráfica: el encabezado más cercano antes de ella (h4/h3/h2), o su aria-label. */
function tituloDe(canvas) {
  let el = canvas.parentElement;
  for (let i = 0; el && i < 5; i++, el = el.parentElement) {
    let h = el.previousElementSibling;
    while (h && !/^H[2-5]$/.test(h.tagName) && !h.querySelector?.("h2,h3,h4,h5")) h = h.previousElementSibling;
    if (h) return (/^H[2-5]$/.test(h.tagName) ? h : h.querySelector("h2,h3,h4,h5")).textContent.replace("?", "").trim();
    const dentro = el.querySelector(":scope > h2, :scope > h3, :scope > h4, :scope > h5");
    if (dentro) return dentro.textContent.replace("?", "").trim();
  }
  return canvas.getAttribute("aria-label") || "Gráfica";
}

/** Notas de la tarjeta de la gráfica (lo que explica cómo leerla), para repetirlas abajo en grande. */
function notasDe(canvas) {
  const caja = canvas.closest(".lienzo, [class*='lienzo']")?.parentElement;
  if (!caja) return [];
  return [...caja.children].filter((e) => e.matches(".nota, .g-busca, .g-veredicto") && e.textContent.trim()).map((e) => e.cloneNode(true));
}

function cerrar() {
  if (!abierta) return;
  abierta.chart.destroy();
  abierta.fondo.remove();
  document.body.classList.remove("g-modal-abierta");
  document.removeEventListener("keydown", tecla, true);
  abierta.antes?.focus?.();
  abierta = null;
}
function tecla(e) { if (e.key === "Escape") { e.stopPropagation(); cerrar(); } }

function abrir(original) {
  cerrar();
  const cfg = original.config;
  const fondo = document.createElement("div");
  fondo.className = "g-modal-fondo";
  fondo.innerHTML = `<div class="g-modal" role="dialog" aria-modal="true" aria-label="Gráfica en grande">
      <div class="g-modal-cab"><h3></h3><button type="button" class="g-cerrar" aria-label="Cerrar" title="Cerrar (Esc)">✕</button></div>
      <div class="g-modal-lienzo"><canvas role="img"></canvas></div>
      <div class="g-modal-notas"></div></div>`;
  fondo.querySelector("h3").textContent = tituloDe(original.canvas);
  fondo.querySelector(".g-modal-notas").append(...notasDe(original.canvas));
  fondo.addEventListener("click", (e) => { if (e.target === fondo) cerrar(); });
  fondo.querySelector(".g-cerrar").onclick = cerrar;
  document.body.append(fondo);
  document.body.classList.add("g-modal-abierta");
  const opciones = { ...cfg.options, responsive: true, maintainAspectRatio: false, animation: false, onClick: null,
                     plugins: { ...(cfg.options.plugins || {}), ampliar: false } };
  const chart = new Chart(fondo.querySelector("canvas"), { type: cfg.type, data: cfg.data, options: opciones, plugins: cfg.plugins });
  abierta = { chart, fondo, antes: document.activeElement };
  document.addEventListener("keydown", tecla, true);
  fondo.querySelector(".g-cerrar").focus();
}

Chart.register({
  id: "ampliar",
  afterInit(chart, _args, opc) {
    if (opc === false || chart.options.plugins?.ampliar === false) return;
    const caja = chart.canvas.parentElement;
    if (!caja || caja.closest(".g-modal") || caja.closest(".pv-spark")) return;
    if (getComputedStyle(caja).position === "static") caja.style.position = "relative";
    const b = document.createElement("button");
    b.type = "button"; b.className = "g-ampliar"; b.textContent = "⤢";
    b.title = "Ver más grande"; b.setAttribute("aria-label", "Ver la gráfica más grande");
    b.onclick = (e) => { e.stopPropagation(); abrir(chart); };
    caja.append(b);
    chart.$ampliar = b;
  },
  afterLayout(chart) {             // solo en gráficas grandes (las mini no lo llevan)
    if (chart.$ampliar) chart.$ampliar.hidden = chart.height < MIN_ALTO;
  },
  afterDestroy(chart) { chart.$ampliar?.remove(); delete chart.$ampliar; },
});

window.Ampliar = { abrir, cerrar };
})();
