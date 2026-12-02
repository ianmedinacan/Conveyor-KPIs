/* Botón «?» de cada sección de mantenimiento: abre el manual de análisis (manual.html) en un panel a la
   derecha, en el capítulo de esa sección. Dentro del panel: índice y ‹ › para pasar a otro capítulo. */
(() => {
"use strict";
const CAPS = [
  ["datos", "1. Los datos"], ["tendencia", "2. Tendencia y señal ÷ ruido"], ["prediccion", "3. Predicción a amarillo y rojo"],
  ["reporte", "4. Pruebas del reporte"], ["picos", "5. Picos y variabilidad"], ["efecto", "6. Efecto de los cambios"],
  ["descartados", "7. Modelos probados y descartados"], ["limites", "8. Supuestos generales y límites"],
  ["refs", "9. Referencias"], ["glosario", "10. Glosario"], ["horas", "11. Mantenimiento por horas"], ["quemadores", "12. Salud de los quemadores"], ["planear", "13. Intervenciones y planeación"], ["arranques", "14. Arranques de los hornos"], ["resumen", "15. Resumen del turno"], ["tiempos", "16. Tiempos muertos"],
];
let cajon = null, marco = null, sel = null, actual = null, boton = null;

function crear() {
  cajon = document.createElement("aside");
  cajon.className = "man-cajon"; cajon.setAttribute("role", "dialog"); cajon.setAttribute("aria-label", "Manual de análisis");
  cajon.innerHTML = `<div class="man-cab"><b>Manual de análisis</b>
      <select aria-label="Capítulo">${CAPS.map(([k, t]) => `<option value="${k}">${t}</option>`).join("")}</select>
      <button type="button" class="btn-sec" data-m="-1" aria-label="Capítulo anterior">‹</button>
      <button type="button" class="btn-sec" data-m="1" aria-label="Capítulo siguiente">›</button>
      <button type="button" class="btn-sec" data-m="x" aria-label="Cerrar">✕</button></div>
    <iframe title="Manual de análisis"></iframe>`;
  document.body.append(cajon);
  marco = cajon.querySelector("iframe"); sel = cajon.querySelector("select");
  sel.onchange = () => ir(sel.value);
  cajon.querySelectorAll("button[data-m]").forEach((b) => (b.onclick = () => {
    if (b.dataset.m === "x") return cerrar();
    const i = CAPS.findIndex(([k]) => k === actual) + +b.dataset.m;
    if (i >= 0 && i < CAPS.length) ir(CAPS[i][0]);
  }));
}
function ir(cap) {
  actual = cap; sel.value = cap;
  const url = "manual.html?embebido#" + cap;
  try {
    if (marco.contentWindow && marco.contentWindow.location.pathname.endsWith("/manual.html")) { marco.contentWindow.location.hash = cap; return; }
  } catch { /* todavía no carga */ }
  marco.src = url;
}
function abrir(cap, b) {
  if (!cajon) crear();
  boton?.classList.remove("on"); boton = b || null; boton?.classList.add("on");
  ir(CAPS.some(([k]) => k === cap) ? cap : "datos");
  requestAnimationFrame(() => cajon.classList.add("abierto"));
}
function cerrar() { cajon?.classList.remove("abierto"); boton?.classList.remove("on"); boton?.focus(); boton = null; }

document.addEventListener("click", (e) => {
  const b = e.target.closest("button.ayuda[data-man]"); if (!b) return;
  e.preventDefault(); e.stopPropagation();
  if (cajon?.classList.contains("abierto") && boton === b) cerrar(); else abrir(b.dataset.man, b);
});
document.addEventListener("keydown", (e) => { if (e.key === "Escape" && cajon?.classList.contains("abierto")) cerrar(); });
window.abrirManual = abrir;
})();
