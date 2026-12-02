// Maqueta de las páginas nuevas del Reporte de motores (mismo estilo sobrio: color solo en lo significativo)
const cab = (t, s) => `<div class="cab"><div><h1 class="ch">${t}</h1><div class="s">${s}</div></div><div class="der">Datos del <b>01/10/2026 al 29/10/2026</b></div></div>`;
const pie = (n) => `<div class="pie"><span>KPI Conveyor · Reporte de motores</span><span>Página ${n} de 9</span></div>`;
Chart.defaults.font.family = '"Segoe UI", Arial, sans-serif'; Chart.defaults.font.size = 8.5; Chart.defaults.color = "#5f5f5f"; Chart.defaults.animation = false;
const ROJO = "#b3261e", AMB = "#9a6400", OSC = "#4a4a4a", GRIS = "#c4c4c4";

// ---------- análisis por motor
const R = {};
for (const [k, d] of Object.entries(MOT)) {
  const rv = recta(d.map((r) => r.x), d.map((r) => r.de));
  const w = welch(d.slice(0, 7).map((r) => r.de), d.slice(-7).map((r) => r.de));
  const tc = rv.ee * 2.08;                                 // t crítico ≈ 2.08 con 20 grados de libertad
  const evs = d.filter((r) => r.am > 0 || r.pi >= 1.4 * r.pr || r.pa >= 1.8 * r.pr);
  const am = d.reduce((s, r) => s + r.am, 0), pmax = d.reduce((a, r) => (r.pi > a.pi ? r : a)), pamax = d.reduce((a, r) => (r.pa / r.pr > a.pa / a.pr ? r : a));
  const sig = rv.p < 0.05 && rv.m > 0, fuerte = sig && Math.round(w.d / w.ma * 100) >= 25, carga = am > 0;
  R[k] = { d, rv, w, tc, evs, am, pmax, pamax, sig, fuerte, carga,
    res: fuerte && carga ? ["sig", "Mucho más irregular y con sobrecargas"] : fuerte ? ["sig", "Mucho más irregular"]
       : carga ? ["umb", sig ? "Sobrecargas · algo más irregular" : "Sobrecargas puntuales"] : sig ? ["leve", "Algo más irregular"] : ["no", "Sin cambio"] };
}

// ---------- página 1: tabla de todos
const filas = Object.entries(R).map(([k, a]) => `<tr>
  <td><b>Motor ${k}</b></td>
  <td class="num">${nf(a.w.ma * 1000, 1)} → ${nf(a.w.mb * 1000, 1)}<span class="sub">${a.w.d >= 0 ? "+" : ""}${nf(a.w.d / a.w.ma * 100, 0)} % · ${pf(a.w.p).startsWith("<") ? "p " + pf(a.w.p) : "p = " + pf(a.w.p)}</span></td>
  <td class="num">${a.rv.m >= 0 ? "+" : ""}${nf(a.rv.m * 1000, 2)} ± ${nf(a.tc * 1000, 2)}<span class="sub">${pf(a.rv.p).startsWith("<") ? "p " + pf(a.rv.p) : "p = " + pf(a.rv.p)}</span></td>
  <td class="num">${nf(a.pmax.pi, 2)} A<span class="sub">${nf(a.pmax.pi / a.pmax.pr, 1)} × · ${dc(a.pmax.dia)}</span></td>
  <td class="num">${nf(a.pamax.pa, 2)} A<span class="sub">${nf(a.pamax.pa / a.pamax.pr, 1)} × · ${dc(a.pamax.dia)}</span></td>
  <td class="num">${nf(a.am, 1)}</td><td class="num">${a.evs.length}</td>
  <td class="res ${a.res[0]}">${a.res[1]}</td></tr>`).join("");
const fue = Object.entries(R).filter(([, a]) => a.fuerte).map(([k]) => k), irr = Object.entries(R).filter(([, a]) => a.sig && !a.fuerte).map(([k]) => k), sob = Object.entries(R).filter(([, a]) => a.carga).map(([k]) => k);
r1.innerHTML = cab("Picos y variabilidad de la corriente", "Qué tan pareja corre la corriente de cada motor y sus sobrecargas · lecturas de cada segundo, solo en marcha") + `
  <table><thead><tr><th>Motor</th><th class="num">Variabilidad (mA)<span class="sub">7 primeros → 7 últimos días</span></th><th class="num">Tendencia de la variabilidad<span class="sub">mA por día ± IC 95 %</span></th>
  <th class="num">Pico en marcha<span class="sub">máximo · veces el promedio</span></th><th class="num">Pico de arranque<span class="sub">máximo · veces el promedio</span></th>
  <th class="num">Min. arriba<span class="sub">del amarillo</span></th><th class="num">Días con<span class="sub">eventos</span></th><th>Resultado</th></tr></thead><tbody>${filas}</tbody></table>
  <h2>Conclusión estadística</h2>
  <ul class="concl">
    <li><span class="fuerte">Mucho más irregular</span> (aumento significativo al 95 % y de 25 % o más): motores ${fue.join(", ")}. Su corriente corre cada vez menos pareja aunque el promedio del día cambie poco.</li>
    <li><span class="fuerte">Algo más irregular</span> (significativo, menos de 25 %): motores ${irr.join(", ")}.</li>
    <li><span class="fuerte">Sobrecargas puntuales:</span> motores ${sob.join(", ")} estuvieron arriba de su umbral amarillo fuera del arranque (en total ${sob.map((k) => nf(R[k].am, 1) + " min").join(", ")}).</li>
    <li><span class="fuerte">Mayor pico de arranque:</span> motor 4, ${nf(R["4"].pamax.pa, 2)} A el ${dc(R["4"].pamax.dia)} (${nf(R["4"].pamax.pa / R["4"].pamax.pr, 1)} × su promedio de ese día).</li>
    <li>Motores ${Object.entries(R).filter(([, a]) => a.res[0] === "no").map(([k]) => k).join(", ")}: sin cambio estadísticamente significativo.</li>
  </ul>
  <div class="texto"><b>Cómo se lee.</b> <i>Variabilidad</i> = desviación estándar de la corriente en marcha, sin los primeros segundos de cada arranque.
  Si sube, hay más fricción irregular (puntos duros de la cadena, lubricación, baleros, alineación). <i>Tendencia</i>: recta por día, con su intervalo de 95 % y su p (p &lt; 0.05 = real).
  <i>Primeros → últimos 7 días</i>: prueba de Welch. <i>Evento</i>: día con minutos arriba del amarillo, un pico ≥ 1.4 × el promedio o un arranque ≥ 1.8 × el promedio.
  Solo la columna «Resultado» lleva color: rojo = aumento significativo de 25 % o más; ámbar = sobrecargas arriba del amarillo; los aumentos pequeños van sin color.</div>` + pie(3);

// ---------- página 2: motor 4
const a4 = R["4"], d4 = a4.d, lab = d4.map((r) => dc(r.dia));
r2.innerHTML = cab("Motor 4 · picos y variabilidad", "Se agrega debajo de la gráfica de corriente, los promedios por semana y la proyección que ya trae la página del motor") + `
  <div class="ficha"><div>
    <dl class="kv">
      <dt>Variabilidad</dt><dd>${nf(a4.w.ma * 1000, 0)} → ${nf(a4.w.mb * 1000, 0)} mA (+${nf(a4.w.d / a4.w.ma * 100, 0)} %)</dd>
      <dt>Tendencia</dt><dd>+${nf(a4.rv.m * 1000, 2)} ± ${nf(a4.tc * 1000, 2)} mA/día · p = ${pf(a4.rv.p)}</dd>
      <dt>Pico en marcha</dt><dd>${nf(a4.pmax.pi, 2)} A el ${dc(a4.pmax.dia)}</dd>
      <dt>Pico de arranque</dt><dd>${nf(a4.pamax.pa, 2)} A el ${dc(a4.pamax.dia)} (${nf(a4.pamax.pa / a4.pamax.pr, 1)} × el promedio)</dd>
      <dt>Arriba del amarillo</dt><dd>${nf(a4.am, 1)} min en ${d4.filter((r) => r.am > 0).length} días</dd>
      <dt>Arranques</dt><dd>${nf(d4.reduce((s, r) => s + r.ar, 0) / d4.reduce((s, r) => s + r.h, 0), 1)} por hora en marcha</dd>
    </dl>
    <h2>Días con eventos</h2>
    <table><thead><tr><th>Día</th><th class="num">Promedio</th><th class="num">Pico en marcha</th><th class="num">Pico de arranque</th><th class="num">Min. arriba</th></tr></thead>
    <tbody>${a4.evs.map((r) => `<tr><td>${dc(r.dia)}</td><td class="num">${nf(r.pr)} A</td><td class="num">${nf(r.pi)} A</td><td class="num">${nf(r.pa)} A</td><td class="num">${nf(r.am, 1)}</td></tr>`).join("")}</tbody></table>
    <div class="texto">La variabilidad subió de forma significativa (p = ${pf(a4.rv.p)}): la corriente del motor 4 pasó a correr irregular a partir del 08/10, con dos días de sobrecarga (22 y 23/10).
    El promedio del día solo pasó de 2.70 a 3.44 A.</div>
  </div><div>
    <h2 style="margin-top:0">Variabilidad por día</h2><div class="lienzo2"><canvas id="v4"></canvas></div>
    <h2>Picos por día</h2><div class="lienzo2"><canvas id="p4"></canvas></div>
    <p class="nota">Puntos grises = cada día · línea roja = tendencia (significativa) · negro = pico en marcha · gris claro = pico de arranque · punteado = amarillo.</p>
  </div></div>` + pie(6);
const opt = (fy) => ({ responsive: true, maintainAspectRatio: false, plugins: { legend: { display: false } }, scales: { x: { grid: { display: false }, ticks: { maxTicksLimit: 8 } }, y: { grid: { color: "#ececec" }, ticks: { callback: fy } } } });
new Chart(v4, { type: "line", data: { labels: lab, datasets: [
  { data: d4.map((r) => r.de * 1000), borderColor: GRIS, backgroundColor: OSC, pointRadius: 2, borderWidth: 1 },
  { data: d4.map((r) => (a4.rv.b + a4.rv.m * r.x) * 1000), borderColor: ROJO, borderWidth: 1.8, pointRadius: 0 }] }, options: opt((v) => v + " mA") });
new Chart(p4, { type: "line", data: { labels: lab, datasets: [
  { data: d4.map((r) => r.pi), borderColor: OSC, backgroundColor: OSC, pointRadius: 2, borderWidth: 1.2 },
  { data: d4.map((r) => r.pa), borderColor: "#9a9a9a", backgroundColor: "#9a9a9a", pointRadius: 2, borderWidth: 1.2 },
  { data: d4.map(() => 4.13), borderColor: "#8a8a8a", borderDash: [3, 3], borderWidth: 1, pointRadius: 0 }] }, options: opt((v) => nf(v, 1) + " A") });

// ---------- página 3: efecto de cada cambio (antes contra después, alineado en el día del cambio)
const xd = (dia) => (new Date(dia) - new Date("2026-10-01")) / 864e5;
const MED = [["Corriente", "pr", (v) => nf(v, 2) + " A", 1], ["Variabilidad", "de", (v) => nf(v * 1000, 0) + " mA", 1000], ["Pico en marcha", "pi", (v) => nf(v, 2) + " A", 1]];
const bloques = EVENTOS.map((e, k) => { const ini = k > 0 ? EVENTOS[k - 1].dia : "0000", fin = k < EVENTOS.length - 1 ? EVENTOS[k + 1].dia : "9999";
  const a = d4.filter((r) => r.dia < e.dia && r.dia >= ini).slice(-14), b = d4.filter((r) => r.dia > e.dia && r.dia < fin).slice(0, 14), x0 = xd(e.dia) - 0.5;
  const f = MED.map((m) => { const va = a.map((r) => r[m[1]]), vb = b.map((r) => r[m[1]]), w = welch(va, vb), it = its([...a, ...b].map((r) => r.x), [...va, ...vb], x0);
    return { m, w, it, salto: it.salto, ver: veredicto(w, it, b.length) }; });
  return { e, a, b, x0, f }; });
r3.innerHTML = cab("Motor 4 · efecto de los cambios de la bitácora", "Días de antes (gris) y de después (negro) de cada cambio, alineados en el día del cambio · reinicie o no") + `
  <div class="ejemplo">Maqueta: los dos cambios son de ejemplo (no están en la bitácora); los datos son reales.</div>
  ${bloques.map((B, k) => `<h2 style="margin-top:${k ? 10 : 2}px">${dc(B.e.dia)} · ${B.e.tipo} <span class="gris" style="text-transform:none;letter-spacing:0;font-weight:400">· ${B.e.reinicia ? "reinicia la tendencia" : "solo anotado"} · ${B.a.length} días antes, ${B.b.length} después</span></h2>
    <div class="tres">${MED.map((m, i) => `<div><div class="nota" style="font-weight:600;color:#1f1f1f">${m[0]}</div><div class="lienzo4" style="height:118px"><canvas id="b${k}_${i}"></canvas></div></div>`).join("")}</div>
    <table style="margin-top:4px"><thead><tr><th>Medida</th><th class="num">Antes</th><th class="num">Después</th><th class="num">Cambio</th><th class="num">p<span class="sub">promedios</span></th><th class="num">Salto en la recta</th><th class="num">p<span class="sub">salto</span></th><th>Resultado</th></tr></thead><tbody>
    ${B.f.map(({ m, w, it, salto, ver }) => `<tr><td>${m[0]}</td><td class="num">${m[2](w.ma)}</td><td class="num">${m[2](w.mb)}</td><td class="num">${w.d >= 0 ? "+" : ""}${nf(w.d / w.ma * 100, 0)} %</td>
      <td class="num">${pf(w.p)}</td><td class="num">${salto >= 0 ? "+" : ""}${m[2](salto)}</td><td class="num">${pf(it.p)}</td><td class="res ${ver.c === "sig" ? "sig" : "no"}">${ver.t}</td></tr>`).join("")}</tbody></table>`).join("")}
  <div class="texto" style="margin-top:6px">«Antes» y «después» = hasta 14 días de cada lado; el día del cambio no cuenta. Promedios: prueba de Welch. Salto en la recta: serie de tiempo interrumpida (descuenta lo que ya venía subiendo o bajando).
  «Tuvo efecto» = salto real (p &lt; 0.05) en la misma dirección que el promedio · «Se debe a la tendencia» = solo cambió el promedio · «Preliminar» = menos de 7 días después.</div>` + pie(8);
bloques.forEach((B, k) => B.f.forEach(({ m, w, ver }, i) => {
  const all = [...B.a, ...B.b];
  new Chart(document.getElementById(`b${k}_${i}`), { data: { datasets: [
    { type: "scatter", data: all.map((r) => ({ x: r.x - B.x0, y: r[m[1]] * m[3] })), backgroundColor: [...B.a.map(() => GRIS), ...B.b.map(() => OSC)], pointRadius: 2.2 },
    { type: "line", data: [{ x: B.a[0].x - B.x0, y: w.ma * m[3] }, { x: 0, y: w.ma * m[3] }], borderColor: "#9a9a9a", borderWidth: 1.5, pointRadius: 0 },
    { type: "line", data: [{ x: 0, y: w.mb * m[3] }, { x: B.b[B.b.length - 1].x - B.x0, y: w.mb * m[3] }], borderColor: ver.c === "sig" ? ROJO : OSC, borderWidth: 1.5, pointRadius: 0 }] },
    plugins: [{ id: "v", afterDraw(c) { const { ctx, chartArea: ar, scales: { x } } = c, px = x.getPixelForValue(0); ctx.save(); ctx.strokeStyle = "#8a8a8a"; ctx.setLineDash([3, 3]); ctx.beginPath(); ctx.moveTo(px, ar.top); ctx.lineTo(px, ar.bottom); ctx.stroke(); ctx.restore(); } }],
    options: { responsive: true, maintainAspectRatio: false, plugins: { legend: { display: false } }, scales: { x: { type: "linear", grid: { display: false }, ticks: { callback: (v) => (v > 0 ? "+" + v : v) } }, y: { grid: { color: "#ececec" }, ticks: { maxTicksLimit: 4, callback: (v) => (m[3] > 1 ? v + " mA" : nf(v, 1) + " A") } } } } });
}));
