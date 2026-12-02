// ------------------------------------------------------------------ TIEMPOS MUERTOS (Conveyor › Producción)
// Se abren y se cierran escaneando el gafete. El servidor revisa el EID y la base cuida las reglas
// (solo 2 EID, un ticket abierto a la vez, no se corrige un ticket cerrado, nada se borra).
// Esta pantalla solo muestra lo que regresa /api/tm y manda lo que se captura.
(() => {
  const AREAS = ["Conveyor (línea)", "Estación de carga", "Estación de descarga", "Horno de secado", "Horno de curado",
                 "Cabina de pintura", "Lavadora / pretratamiento", "Otra"];
  const REFRESCO_MS = 15000;
  const el = (id) => document.getElementById(id);
  const esc = (t) => String(t ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  const n1 = (x) => (x == null ? "–" : Number(x).toLocaleString("es-MX", { maximumFractionDigits: 1 }));
  const hhmm = (iso) => (iso ? iso.slice(11, 16) : "");
  const fechaCorta = (iso) => (iso ? `${iso.slice(8, 10)}/${iso.slice(5, 7)}` : "");
  const dosDig = (n) => String(n).padStart(2, "0");
  const reloj = (ms) => { const s = Math.max(0, Math.floor(ms / 1000)); return `${dosDig(Math.floor(s / 3600))}:${dosDig(Math.floor(s / 60) % 60)}:${dosDig(s % 60)}`; };
  const hace = (ms) => { const m = Math.max(0, Math.round(ms / 60000)); return m < 60 ? `${m} min` : `${Math.floor(m / 60)} h ${m % 60} min`; };

  const st = { visible: false, dia: "", datos: null, desfase: 0, timer: null, tic: null, ocupado: false, cargando: false };
  const ahora = () => Date.now() + st.desfase;          // hora del servidor (la base)
  const abierto = () => st.datos?.datos?.tickets?.find((t) => t.estado === "ABIERTO") || null;
  const motivos = () => st.datos?.datos?.motivos || [];

  // ---------------------------------------------------------------- carga
  async function cargar() {
    if (st.cargando) return;
    st.cargando = true;
    try {
      const q = st.dia ? "?dia=" + encodeURIComponent(st.dia) : "";
      const d = await pedir("/api/tm" + q);
      st.datos = d; st.desfase = (d.datos?.ahoraMs ?? Date.now()) - Date.now();
      if (!st.dia) el("tm-fecha").value = d.dia;
      el("tm-error").hidden = true;
      pintar();
    } catch (e) {
      el("tm-error").hidden = false; el("tm-error").textContent = e.message;
      if (!st.datos) { el("tm-tiles").innerHTML = ""; el("tm-filas").innerHTML = ""; el("tm-motivos").innerHTML = ""; el("tm-actual").innerHTML = ""; }
    } finally { st.cargando = false; }
  }

  // ---------------------------------------------------------------- pintar
  function pintar() {
    const D = st.datos; if (!D) return;
    const dia = D.dia;
    const tks = (D.datos.tickets || []).filter((t) => t.dia === dia || t.estado === "ABIERTO");
    const delDia = tks.filter((t) => t.dia === dia);
    const ab = abierto();
    el("tm-nota").textContent = `Día de producción ${fechaCorta(dia)} (de 07:00 a 07:00) · se abren y cierran con el gafete de los EID autorizados`
      + (D.puedeEscribir ? "" : " · esta compu todavía no puede abrir ni cerrar (falta la contraseña de tm_escritura)");

    // tiles
    const tot = delDia.reduce((a, t) => a + (Number(t.minutos) || 0), 0);
    const por = {};
    for (const t of delDia) { const k = t.motivoFinal || t.motivo || "Sin motivo"; (por[k] ||= { min: 0, n: 0 }); por[k].min += Number(t.minutos) || 0; por[k].n++; }
    const orden = Object.entries(por).sort((a, b) => b[1].min - a[1].min);
    const largo = delDia.reduce((m, t) => (!m || (Number(t.minutos) || 0) > (Number(m.minutos) || 0) ? t : m), null);
    el("tm-tiles").innerHTML = `
      <div class="tile"><span class="t-label">Tickets del día</span><span class="t-valor">${delDia.length}</span>
        <span class="t-sub">${ab ? "1 abierto ahora" : "ninguno abierto"}</span></div>
      <div class="tile"><span class="t-label">Tiempo muerto justificado</span><span class="t-valor">${n1(tot)} min</span>
        <span class="t-sub">${delDia.some((t) => t.estado === "ABIERTO") ? "incluye el abierto (sigue sumando)" : "tickets del día"}</span></div>
      <div class="tile"><span class="t-label">Ticket más largo</span>
        <span class="t-valor">${largo ? n1(largo.minutos) + " min" : "–"}</span>
        <span class="t-sub">${largo ? `#${largo.id} · ${esc(largo.motivoFinal || largo.motivo)}${largo.estado === "ABIERTO" ? " (abierto)" : ""}` : "sin tickets"}</span></div>
      <div class="tile"><span class="t-label">Motivo más común</span>
        <span class="t-valor" style="font-size:20px">${orden.length ? esc(orden[0][0]) : "–"}</span>
        <span class="t-sub">${orden.length ? `${n1(orden[0][1].min)} min en ${orden[0][1].n} ticket${orden[0][1].n === 1 ? "" : "s"}` : "sin tickets"}</span></div>`;

    // escaner
    const sc = el("tm-scan"), inp = el("tm-eid");
    sc.className = "tm-scan" + (!D.puedeEscribir ? " bloq" : ab ? " cerrar" : "");
    el("tm-scan-t").textContent = !D.puedeEscribir ? "Solo lectura: falta configurar el usuario de escritura"
      : ab ? `Escanea tu gafete para CERRAR el ticket #${ab.id}` : "Escanea tu gafete para ABRIR un tiempo muerto";
    inp.disabled = !D.puedeEscribir;
    el("tm-validar").disabled = !D.puedeEscribir;

    // ticket abierto
    const act = el("tm-actual");
    if (ab) {
      act.innerHTML = `<div class="tm-ab"><div class="cab"><b>Ticket #${ab.id} abierto · ${esc(ab.motivo)}</b><span class="r" id="tm-reloj">${reloj(ahora() - ab.inicioMs)}</span></div>
        <dl><dt>Desde</dt><dd>${ab.dia !== D.hoy ? fechaCorta(ab.inicio) + " " : ""}${hhmm(ab.inicio)} (cuando se abrió el ticket)</dd>
        <dt>Área</dt><dd>${esc(ab.area)}</dd><dt>Abrió</dt><dd>${esc(ab.abre)}</dd>
        ${ab.comentario ? `<dt>Comentario</dt><dd>${esc(ab.comentario)}</dd>` : ""}</dl></div>`;
    } else {
      act.innerHTML = `<div class="tm-sin">● Sin tiempos muertos abiertos</div>`;
    }

    // por motivo
    const mx = Math.max(1, ...orden.map(([, v]) => v.min));
    el("tm-mot-nota").textContent = `Minutos del día ${fechaCorta(dia)} por motivo (el confirmado al cerrar)`;
    el("tm-motivos").innerHTML = orden.length
      ? orden.map(([k, v]) => `<div class="tm-br"><span>${esc(k)}</span><i style="width:${(100 * v.min / mx).toFixed(1)}%"></i><span>${n1(v.min)} min</span></div>`).join("")
      : `<p class="nota">Sin tickets este día.</p>`;

    // tabla
    el("tm-filas").innerHTML = tks.length ? tks.map((t) => {
      const a = t.estado === "ABIERTO", otroDia = t.dia !== dia;
      const ini = (otroDia || fechaCorta(t.inicio) !== fechaCorta(t.fin || t.inicio) ? fechaCorta(t.inicio) + " " : "") + hhmm(t.inicio);
      const mot = t.motivoCambio ? `${esc(t.motivoFinal)} <span class="nota" title="Al abrir: ${esc(t.motivo)}">(al abrir: ${esc(t.motivo)})</span>` : esc(t.motivo);
      const txt = [t.comentario, t.accion ? "→ " + t.accion : ""].filter(Boolean).map(esc).join("<br>");
      return `<tr class="${a ? "abierto" : ""}"><td class="num">${t.id}</td>
        <td><span class="tm-c ${a ? "ab" : "ce"}">${a ? "Abierto" : "Cerrado"}</span></td>
        <td>${ini} → ${a ? "…" : hhmm(t.fin)}</td><td class="num">${a ? "corriendo" : n1(t.minutos) + " min"}</td>
        <td>${mot}<div class="nota">${esc(t.area)}</div></td><td>${esc(t.abre)}${t.cierra ? " / " + esc(t.cierra) : ""}</td><td class="txt">${txt}</td></tr>`;
    }).join("") : `<tr><td colspan="7" class="nota">Sin tickets este día.</td></tr>`;
  }

  // reloj del ticket abierto (cada segundo, sin pedir nada al servidor)
  function tic() {
    const ab = abierto(), r = el("tm-reloj");
    if (ab && r) r.textContent = reloj(ahora() - ab.inicioMs);
    const h = el("tmd-hora");
    if (h) h.textContent = new Date(ahora()).toLocaleTimeString("es-MX", { hour: "2-digit", minute: "2-digit", second: "2-digit" });
  }

  // ---------------------------------------------------------------- escaneo
  function mensaje(texto, clase) {
    const m = el("tm-msg");
    m.hidden = !texto; m.textContent = texto || ""; m.className = "tm-msg " + (clase || "");
    clearTimeout(mensaje.t);
    if (texto) mensaje.t = setTimeout(() => { m.hidden = true; }, 20000);
  }
  async function enviar(url, cuerpo) {
    let r;
    const ctl = new AbortController(), t = setTimeout(() => ctl.abort(), 25000);
    try { r = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(cuerpo), cache: "no-store", signal: ctl.signal }); }
    catch (e) { throw new Error(e?.name === "AbortError" ? "La página tardó más de 25 s en responder (¿la base no deja entrar a tm_escritura?). Intenta otra vez." : "No hay conexión con la página."); }
    finally { clearTimeout(t); }
    let d = null; try { d = await r.json(); } catch { /* sin cuerpo */ }
    if (!r.ok) { const e = new Error(d?.error || `Error ${r.status}`); e.codigo = r.status; throw e; }
    return d;
  }
  async function escanear() {
    const inp = el("tm-eid"), eid = inp.value.trim();
    inp.value = "";
    if (!eid || st.ocupado) return;
    st.ocupado = true;
    mensaje(`Validando EID ${eid}…`, "info");
    try {
      const r = await enviar("/api/tm/escanear", { eid });
      if (!r.permitido) { mensaje(r.mensaje || "Ese EID no está autorizado.", "mal"); return; }
      mensaje(`✔ ${r.nombre}${r.puesto ? " · " + r.puesto : ""}`, "ok");
      await cargar();                                   // por si alguien más abrió o cerró
      const ab = abierto();
      if (r.para === "CERRAR" || ab) {
        if (ab) dialogoCerrar(eid, r, ab); else mensaje("Ya no hay ticket abierto. Escanea otra vez para abrir uno.", "info");
      } else dialogoAbrir(eid, r);
    } catch (e) { mensaje(e.message, "mal"); }
    finally { st.ocupado = false; }
  }

  // ---------------------------------------------------------------- diálogos
  let fondo = null;
  function cerrarDialogo() {
    fondo?.remove(); fondo = null; document.body.classList.remove("g-modal-abierta");
    document.removeEventListener("keydown", teclaDialogo);
    if (st.visible) setTimeout(() => el("tm-eid")?.focus(), 0);
  }
  function teclaDialogo(e) { if (e.key === "Escape") cerrarDialogo(); }
  function dialogo(titulo, html) {
    cerrarDialogo();
    fondo = document.createElement("div"); fondo.className = "g-modal-fondo";
    fondo.innerHTML = `<div class="g-modal tm-modal" role="dialog" aria-modal="true" aria-label="${esc(titulo)}">
      <div class="g-modal-cab"><h3>${esc(titulo)}</h3><button type="button" class="g-cerrar" aria-label="Cancelar" title="Cancelar (Esc)">✕</button></div>${html}</div>`;
    document.body.append(fondo); document.body.classList.add("g-modal-abierta");
    fondo.querySelector(".g-cerrar").onclick = cerrarDialogo;
    fondo.querySelector("[data-cancelar]").onclick = cerrarDialogo;
    fondo.addEventListener("mousedown", (e) => { if (e.target === fondo) cerrarDialogo(); });
    document.addEventListener("keydown", teclaDialogo);
    // si nadie lo termina en 5 min, se cierra (el gafete se tiene que volver a escanear)
    const f = fondo; setTimeout(() => { if (fondo === f) { cerrarDialogo(); mensaje("Se canceló por tiempo. Escanea otra vez.", "info"); } }, 5 * 60000);
    return fondo;
  }
  const botonesMotivo = (sel) => motivos().map((m) =>
    `<button type="button" data-m="${m.id}" aria-pressed="${m.id === sel}">${esc(m.nombre)}</button>`).join("");
  function enlazarMotivos(f, alCambiar) {
    let sel = null;
    const b = f.querySelectorAll(".tm-mot button");
    b.forEach((x) => { if (x.getAttribute("aria-pressed") === "true") sel = +x.dataset.m; x.onclick = () => {
      sel = +x.dataset.m; b.forEach((y) => y.setAttribute("aria-pressed", String(y === x))); alCambiar?.(sel); }; });
    return () => sel;
  }
  const quien = (r, eid) => `<div class="tm-quien">✔ ${esc(r.nombre)}${r.puesto ? " · " + esc(r.puesto) : ""} (EID ${esc(eid)})</div>`;

  function dialogoAbrir(eid, r) {
    const f = dialogo("Abrir ticket de tiempo muerto", `${quien(r, eid)}
      <div class="tm-campo"><span class="lbl">Inicio</span><div><b id="tmd-hora"></b> · la hora en que se abre el ticket (al dar «Abrir ticket»)</div></div>
      <div class="tm-campo"><span class="lbl">¿Por qué está parado? (motivo)</span><div class="tm-mot">${botonesMotivo(null)}</div></div>
      <div class="tm-campo"><label for="tmd-area">Área</label><select id="tmd-area">${AREAS.map((a) => `<option>${esc(a)}</option>`).join("")}</select></div>
      <div class="tm-campo"><label for="tmd-com" id="tmd-com-l">Comentario (opcional)</label><textarea id="tmd-com" maxlength="500" placeholder="Qué se ve, dónde, carrito…"></textarea></div>
      <div class="tm-err" id="tmd-err" hidden></div>
      <div class="tm-btns"><button type="button" class="btn-sec" data-cancelar>Cancelar</button><button type="button" class="tm-rojo" id="tmd-ok">Abrir ticket</button></div>`);
    const pide = (id) => !!motivos().find((m) => m.id === id)?.pideComentario;
    tic();
    const motivo = enlazarMotivos(f, (id) => { el("tmd-com-l").textContent = pide(id) ? "Comentario (obligatorio con este motivo)" : "Comentario (opcional)"; });
    f.querySelector(".tm-mot button")?.focus();
    el("tmd-ok").onclick = async () => {
      const err = el("tmd-err"), m = motivo(), com = el("tmd-com").value.trim();
      err.hidden = true;
      if (!m) { err.hidden = false; err.textContent = "Escoge el motivo."; return; }
      if (pide(m) && !com) { err.hidden = false; err.textContent = "Con este motivo el comentario es obligatorio."; el("tmd-com").focus(); return; }
      const b = el("tmd-ok"); b.disabled = true;
      try {
        const res = await enviar("/api/tm/abrir", { eid, inicioMs: null, motivoId: m, area: el("tmd-area").value, comentario: com || null });
        cerrarDialogo(); mensaje(`Ticket #${res.ticketId} abierto por ${r.nombre}. Para cerrarlo, escanea otra vez.`, "ok");
        await cargar();
      } catch (e) { err.hidden = false; err.textContent = e.message; b.disabled = false; if (e.codigo === 409) cargar(); }
    };
  }

  function dialogoCerrar(eid, r, ab) {
    const f = dialogo(`Cerrar ticket #${ab.id}`, `${quien(r, eid)}
      <p class="nota" style="margin:0">Abierto desde las ${hhmm(ab.inicio)} por ${esc(ab.abre)} · ${hace(ahora() - ab.inicioMs)} · ${esc(ab.motivo)} · ${esc(ab.area)}</p>
      ${ab.comentario ? `<p class="nota" style="margin:4px 0 0">Comentario: ${esc(ab.comentario)}</p>` : ""}
      <div class="tm-campo"><label for="tmd-acc">¿Qué se hizo? (acción, obligatorio)</label><textarea id="tmd-acc" maxlength="500" placeholder="Qué se reparó, ajustó o cambió…"></textarea></div>
      <div class="tm-campo"><span class="lbl">¿El motivo fue el correcto? (si no, escoge el real)</span><div class="tm-mot">${botonesMotivo(motivos().find((m) => m.nombre === ab.motivo)?.id ?? null)}</div></div>
      <p class="nota" style="margin:0">Al cerrar ya no se puede corregir.</p>
      <div class="tm-err" id="tmd-err" hidden></div>
      <div class="tm-btns"><button type="button" class="btn-sec" data-cancelar>Cancelar</button><button type="button" class="tm-prim" id="tmd-ok">Cerrar ticket</button></div>`);
    const motivo = enlazarMotivos(f);
    el("tmd-acc").focus();
    el("tmd-ok").onclick = async () => {
      const err = el("tmd-err"), acc = el("tmd-acc").value.trim();
      err.hidden = true;
      if (!acc) { err.hidden = false; err.textContent = "Escribe qué se hizo."; el("tmd-acc").focus(); return; }
      const b = el("tmd-ok"); b.disabled = true;
      try {
        await enviar("/api/tm/cerrar", { eid, ticketId: ab.id, accion: acc, motivoId: motivo() });
        cerrarDialogo(); mensaje(`Ticket #${ab.id} cerrado por ${r.nombre}.`, "ok");
        await cargar();
      } catch (e) { err.hidden = false; err.textContent = e.message; b.disabled = false; if (e.codigo === 409) cargar(); }
    };
  }

  // ---------------------------------------------------------------- eventos
  // Lector de gafete: unos mandan Enter al final, otros Tab y otros nada. Se valida con Enter, con Tab,
  // con el botón, o solo: si las teclas llegaron muy rápido (lector) y luego hay una pausa de 0.3 s.
  const inpEid = el("tm-eid"), lector = { t0: 0, t1: 0, n: 0, timer: null };
  inpEid.addEventListener("keydown", (e) => {
    if (e.key === "Enter" || e.key === "NumpadEnter" || (e.key === "Tab" && inpEid.value.trim())) { e.preventDefault(); clearTimeout(lector.timer); escanear(); }
  });
  inpEid.addEventListener("input", () => {
    const ahoraMs = performance.now();
    if (!inpEid.value) { lector.n = 0; return; }
    if (lector.n === 0 || ahoraMs - lector.t1 > 500) { lector.t0 = ahoraMs; lector.n = 0; }
    lector.n++; lector.t1 = ahoraMs;
    clearTimeout(lector.timer);
    lector.timer = setTimeout(() => {
      const largo = inpEid.value.trim().length, rapido = lector.n >= 3 && (lector.t1 - lector.t0) / (lector.n - 1) < 60;
      if (largo >= 3 && rapido) escanear();
    }, 300);
  });
  el("tm-validar").onclick = () => { clearTimeout(lector.timer); escanear(); };
  // Si el cursor no está en ningún campo, lo que escribe el lector se manda a la caja del EID.
  document.addEventListener("keydown", (e) => {
    if (!st.visible || fondo || inpEid.disabled || e.ctrlKey || e.altKey || e.metaKey) return;
    const a = document.activeElement;
    if (a === inpEid || (a && (a.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(a.tagName)))) return;
    if (e.key.length === 1) { e.preventDefault(); inpEid.focus(); inpEid.value += e.key; inpEid.dispatchEvent(new Event("input")); }
    else if ((e.key === "Enter" || e.key === "NumpadEnter") && inpEid.value.trim()) { e.preventDefault(); escanear(); }
  });
  el("tm-fecha").addEventListener("change", () => { st.dia = el("tm-fecha").value || ""; cargar(); });
  el("tm-hoy").onclick = () => { st.dia = ""; el("tm-fecha").value = ""; cargar(); };
  document.addEventListener("visibilitychange", () => { if (st.visible && !document.hidden) cargar(); });

  /** La llama app.js al cambiar de pestaña: visible = la pestaña Tiempos muertos está abierta. */
  window.mostrarTiempos = (visible) => {
    if (visible === st.visible) { if (visible) cargar(); return; }
    st.visible = visible;
    clearInterval(st.timer); clearInterval(st.tic);
    if (!visible) { cerrarDialogo(); return; }
    cargar();
    st.timer = setInterval(() => { if (!document.hidden && !fondo) cargar(); }, REFRESCO_MS);
    st.tic = setInterval(tic, 1000);
    setTimeout(() => el("tm-eid")?.focus(), 50);
  };
})();
