// ------------------------------------------------------------------ DJs SIN PLANO (Tablero)
// Lee /api/planos?dia= (el servidor pide la API del sistema de Planos HICH y cruza los carritos con la base).
// Se carga cada vez que se cargan los «DJs del día» (app.js llama window.alCargarDjs con el mismo día).
(() => {
  const NOMBRES = { DJ_UNRELEASED: "No liberada", DJ_CANCELADA: "Cancelada", DJ_FAILED_CLOSE: "Falla de cierre", DJ_CERRADA: "Completa", OTRA: "Otro motivo" };
  const ORDEN = Object.keys(NOMBRES);
  const el = (id) => document.getElementById(id);
  const esc = (t) => String(t ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const n0 = (x) => (x == null ? "–" : Number(x).toLocaleString("es-MX"));
  const st = { dia: "", cargando: false, abiertas: new Set() };
  const chip = (c) => `<span class="sp-chip"><i class="sp-p ${esc(c)}"></i>${esc(NOMBRES[c] || c)}</span>`;
  // hora corta; si es del día siguiente (antes de las 07:00), con su fecha
  const hora = (iso, dia) => (!iso ? "" : iso.slice(0, 10) !== dia ? `${iso.slice(11, 16)} (${iso.slice(8, 10)}/${iso.slice(5, 7)})` : iso.slice(11, 16));

  function pill(texto, clase) { return `<span class="pill ${clase}"><span class="d"></span><span>${esc(texto)}</span></span>`; }
  function estado(e) {
    // /api/estado de HICH: se muestran sus valores sencillos (ej. plc: OK, hich: OK)
    if (!e || typeof e !== "object") return "";
    return Object.entries(e).filter(([, v]) => v == null || typeof v !== "object").slice(0, 4).map(([k, v]) => {
      const t = String(v ?? "–"), bien = v === true || /^(ok|conectado|true|en l[ií]nea|online|activo)$/i.test(t), mal = v === false || /error|falla|desconect|false|offline/i.test(t);
      return pill(`${k.toUpperCase()} ${typeof v === "boolean" ? (v ? "OK" : "sin conexión") : t}`, bien ? "ok" : mal ? "mal" : "gris");
    }).join("");
  }

  async function cargar() {
    if (st.cargando || !st.dia) return;
    st.cargando = true;
    try {
      const d = await pedir("/api/planos?dia=" + encodeURIComponent(st.dia));
      if (d.dia !== st.dia) return;                         // ya cambiaron de día
      pintar(d);
    } catch (e) {
      el("sp-est").innerHTML = pill("Sin datos", "mal");
      el("sp-error").hidden = false; el("sp-error").textContent = e.message; el("sp-cuerpo").hidden = true;
    } finally { st.cargando = false; }
  }

  function pintar(d) {
    const err = el("sp-error"), cuerpo = el("sp-cuerpo");
    if (d.error) {
      el("sp-est").innerHTML = pill(d.configurado ? "Planos HICH sin respuesta" : "Falta configurar", "mal");
      err.hidden = false; err.textContent = d.error; cuerpo.hidden = true;
      return;
    }
    el("sp-est").innerHTML = pill("Planos HICH conectado", "ok") + estado(d.estado);
    err.hidden = !d.errorBase; err.textContent = d.errorBase ? "No se pudieron contar los carritos en la base: " + d.errorBase : "";
    cuerpo.hidden = false;

    const pct = d.djsDia > 0 ? ` (${Math.round(100 * d.djs / d.djsDia)} %)` : "";
    el("sp-res").innerHTML = `
      <div class="tile"><span class="t-label">DJs sin plano</span><span class="t-valor ${d.djs ? "mal" : ""}">${n0(d.djs)}</span>
        <span class="t-sub">de ${n0(d.djsDia)} DJs del día${pct}</span></div>
      <div class="tile"><span class="t-label">Carritos cargados con esas DJs</span><span class="t-valor">${n0(d.carritos)}</span>
        <span class="t-sub">de ${n0(d.carritosDia)} carritos con DJ en el día</span></div>
      <div class="tile"><span class="t-label">Veces en el registro</span><span class="t-valor">${n0(d.renglones)}</span>
        <span class="t-sub">renglones del registro de HICH (con repetidas)</span></div>`;
    el("sp-cats").innerHTML = ORDEN.map((c) => { const n = d.porCategoria?.[c] || 0;
      return `<span class="sp-cat ${n ? "" : "cero"}"><i class="sp-p ${c}"></i>${NOMBRES[c]} <b>${n}</b></span>`; }).join("");

    const tb = el("sp-tabla").querySelector("tbody"), tf = el("sp-tabla").querySelector("tfoot");
    if (!d.filas.length) {
      tb.innerHTML = `<tr><td colspan="7" class="nota">Ninguna DJ se quedó sin plano en este día de producción.</td></tr>`; tf.innerHTML = ""; return;
    }
    tb.innerHTML = d.filas.map((f, i) => {
      const abierta = st.abiertas.has(f.dj);
      const fila = `<tr class="sp-fila ${abierta ? "abierta" : ""}" data-i="${i}" title="Ver sus renglones del registro">
        <td><b>${esc(f.dj)}</b></td><td>${chip(f.categoria)}</td>
        <td class="num">${f.carritos == null ? "–" : n0(f.carritos)}</td><td class="num">${n0(f.veces)}</td>
        <td class="num">${hora(f.primera, d.dia)}</td><td class="num">${hora(f.ultima, d.dia)}</td><td class="txt">${esc(f.mensaje)}</td></tr>`;
      const det = !abierta ? "" : `<tr class="sp-det"><td colspan="7"><div class="sp-det"><table>
          <thead><tr><th>Hora</th><th>Motivo</th><th>Carrito</th><th>Carro</th><th>Mensaje del portal</th><th>Detalle</th></tr></thead><tbody>
          ${f.renglones.map((r) => `<tr><td>${hora(r.cuando, d.dia)}</td><td>${chip(r.categoria)}</td><td>${esc(r.carrier)}</td><td>${esc(r.carro)}</td>
            <td class="txt">${esc(r.mensaje)}</td><td class="txt">${esc(r.detalle)}</td></tr>`).join("")}
          </tbody></table>${f.veces > f.renglones.length ? `<p class="nota">Se muestran los ${f.renglones.length} más recientes de ${f.veces}.</p>` : ""}</div></td></tr>`;
      return fila + det;
    }).join("");
    tb.querySelectorAll("tr.sp-fila").forEach((tr) => (tr.onclick = () => {
      const f = d.filas[+tr.dataset.i];
      if (st.abiertas.has(f.dj)) st.abiertas.delete(f.dj); else st.abiertas.add(f.dj);
      pintar(d);
    }));
    tf.innerHTML = `<tr><td><b>${d.filas.length} DJ${d.filas.length === 1 ? "" : "s"}</b></td><td></td><td class="num"><b>${n0(d.carritos)}</b></td>
      <td class="num"><b>${n0(d.renglones)}</b></td><td colspan="3"></td></tr>`;
  }

  /** La llama app.js cada vez que carga los «DJs del día» (cambio de día o cada 30 s con el día en curso). */
  window.alCargarDjs = (dia) => {
    if (!dia) return;
    if (dia !== st.dia) st.abiertas.clear();
    st.dia = dia;
    cargar();
  };
})();
