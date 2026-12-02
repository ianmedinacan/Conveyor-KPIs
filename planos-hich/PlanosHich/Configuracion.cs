namespace PlanosHich;

/// <summary>
/// Toda la configuración del monitor. Se llena desde la sección "Monitor"
/// de appsettings.json; los valores de aquí son solo el respaldo si falta
/// alguno en el archivo.
/// </summary>
public sealed class Configuracion
{
    // ---------- de dónde se leen los carritos ----------
    /// <summary>
    /// "plc"  = directo del PLC (PlcIp / PlcSlot), como siempre.
    /// "base" = de la tabla carriers_conveyor de la base "conveyor" (la llena
    ///          Carritos_Monitor_pg.py); servidor y usuario en "Base".
    /// </summary>
    public string FuenteCarritos { get; set; } = "plc";
    /// <summary>Conexión a la base cuando FuenteCarritos = "base" (solo lectura).</summary>
    public ConfigBase Base { get; set; } = new();
    public bool CarritosDesdeBase => string.Equals((FuenteCarritos ?? "").Trim(), "base", StringComparison.OrdinalIgnoreCase);

    // ---------- PLC ----------
    public string PlcIp { get; set; } = "192.168.1.201";
    public int PlcSlot { get; set; } = 0;
    public string CarritosPrograma { get; set; } = "Program:ccs_ConveyorProgram.";
    /// <summary>
    /// Tag de PartParameters[0] del que salen las piezas del carrito.
    /// "QTY" (por omisión) o "QTY_s".
    /// </summary>
    public string CampoPiezas { get; set; } = "QTY";
    public int CarritosTotal { get; set; } = 200;
    public int CarritosLote { get; set; } = 40;
    public double PlcPollSegundos { get; set; } = 1;
    /// <summary>
    /// Cada cuánto se vuelve a pedir el Job de un carrito aunque su reader no
    /// haya cambiado (por si el Job cambia sin moverse). En cada ciclo normal
    /// solo se leen Carrier_Number y Reader_Data.
    /// </summary>
    public double PlcRefrescoJobSegundos { get; set; } = 10;
    public double PlcTimeoutSegundos { get; set; } = 5;
    public Dictionary<string, string> TiposCampos { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // ---------- consolidados ----------
    public string MarcaConsolidado { get; set; } = "C";
    public int MaxDjsConsolidado { get; set; } = 4;
    /// <summary>
    /// Minutos que un carrito puede estar en "En cola" sin llegar a su
    /// estación; después se quita solo (por ejemplo, si lo sacaron de la
    /// línea o el PLC no reportó su reader). 0 = nunca.
    /// </summary>
    public double MinutosMaxEnCola { get; set; } = 60;
    public int RotacionSegundos { get; set; } = 5;

    // ---------- readers ----------
    public int ReaderCola { get; set; } = 11;
    public int? ReaderEstacion1 { get; set; } = 12;
    public int ReaderPrevio2 { get; set; } = 13;
    public int ReaderEstacion2 { get; set; } = 14;

    public bool IgnorarSinJob { get; set; } = true;
    public List<string> JobsSinPlano { get; set; } = new();
    public List<string> JobsMostrarSinPlano { get; set; } = new();
    /// <summary>
    /// false (normal) = un carrito vacío (sin Job, NULL o PASS) no aparece en
    /// la lista "en camino" ni cambia el tablero: se queda el plano anterior.
    /// true = como antes: los Jobs de JobsMostrarSinPlano se muestran sin plano.
    /// </summary>
    public bool MostrarCarritosVacios { get; set; } = true;
    public bool DebugPlc { get; set; }

    // ---------- HICH ----------
    public string BaseUrl { get; set; } = "https://hich.honeywell.com/ProductMapsApp";
    public string Pestana { get; set; } = "Dj & Plano";
    public string? PestanaRespaldo { get; set; } = "Planos Transnorm";
    public double TimeoutDescargaSegundos { get; set; } = 20;
    public bool VerificarSsl { get; set; } = true;
    public Dictionary<string, List<string>> BotonesBuscar { get; set; } = new();
    public Dictionary<string, List<string>> BotonesPlano { get; set; } = new();
    public string TransnormDropdownEtiqueta { get; set; } = "Tipo de búsqueda";
    public string TransnormDropdownTexto { get; set; } = "Paquetes de Ingeniería";
    public string ModoNavegador { get; set; } = "headless";
    public string PerfilNavegador { get; set; } = "perfil_hich";
    public string CarpetaEdgeDriver { get; set; } = "";
    public double EsperaTrasNavegar { get; set; } = 1.5;
    public double EsperaTrasBuscar { get; set; } = 2.0;
    public double EsperaTrasAbrirPlano { get; set; } = 1.5;
    /// <summary>
    /// true = en HICH se espera a que aparezca lo que se necesita (campo de
    /// búsqueda, botón del plano, liga del PDF) en lugar de pausas fijas.
    /// false = como antes: pausas fijas (EsperaTras*).
    /// </summary>
    public bool BusquedaRapida { get; set; } = true;
    /// <summary>
    /// true = entre DJs no se recarga el portal si ya está en la pestaña
    /// correcta. Apagado por omisión: con el visor del plano abierto, HICH
    /// tapa el campo de búsqueda y Selenium no puede escribir la DJ.
    /// </summary>
    public bool ReusarPaginaHich { get; set; } = false;

    // ---------- color ----------
    public bool LeerColor { get; set; } = true;
    public bool AbrirPlano { get; set; } = true;
    /// <summary>
    /// Servicio de MES que entrega el plano de una DJ. {dj} (o {job}) se
    /// cambia por la DJ. La info de la DJ (color, avisos) se sigue buscando
    /// en HICH, pero el PDF se pide aquí. Vacía = el plano se saca de HICH
    /// con "Ver Plano", como antes.
    /// </summary>
    public string UrlPlanoApi { get; set; } =
        "https://hich.honeywell.com/MES/api/mesdata/getdwgoracle?data={dj}&typeData=job";
    /// <summary>Si el servicio no da el plano, buscarlo en HICH como antes.</summary>
    public bool PlanoApiRespaldoHich { get; set; } = true;
    public bool PlanoDesdeApi => !string.IsNullOrWhiteSpace(UrlPlanoApi);
    public bool DebugVolcado { get; set; }
    public List<string> EncabezadosComponentes { get; set; } = new();
    public string ColumnaDescripcion { get; set; } = "Description";
    public List<string> PalabrasPintura { get; set; } = new();
    public int? FilaColorRespaldo { get; set; } = 2;
    public string EtiquetaColor { get; set; } = "Color";

    // ---------- tablero ----------
    public bool Tablero { get; set; } = true;
    public string CarpetaTablero { get; set; } = "tablero";
    public int PuertoTablero { get; set; } = 8765;
    public bool AbrirVentana { get; set; } = true;
    public List<int> EstacionesConVentana { get; set; } = new();
    public string? TableroHostFijo { get; set; }
    public double RetrasoTableroMinSegundos { get; set; } = 0;
    public double RetrasoTableroMaxSegundos { get; set; } = 2;

    // ---------- monitoreo ----------
    public double IntervaloSegundos { get; set; } = 1;
    public bool ProcesarTodas { get; set; }
    public bool ReprocesarIgual { get; set; } = true;
    public int ReiniciarCadaNBusquedas { get; set; } = 50;
    public double ReiniciarCadaNHoras { get; set; } = 8;
    public double LimpiarCacheCadaNHoras { get; set; } = 24;
    public double BorrarPlanosSueltosTrasHoras { get; set; } = 2;
    /// <summary>
    /// Minutos que se recuerda el plano de una DJ ya encontrada, para no
    /// buscarla otra vez en HICH si llega en otro carrito. 0 = apagado.
    /// </summary>
    public double CachePlanosMinutos { get; set; } = 40;
    public string CarpetaCachePlanos { get; set; } = "cache_planos";

    // ---------- registro ----------
    public string CarpetaRegistros { get; set; } = "registros";
    public bool GuardarCapturas { get; set; } = false;
    public int DiasConservarCapturas { get; set; } = 30;
    public int DiasConservarLogs { get; set; } = 60;
    public List<CategoriaError> CategoriasError { get; set; } = new();
    public string CategoriaOtra { get; set; } = "OTRA";

    // ---------- etiquetas ----------
    public ConfigEtiquetas Etiquetas { get; set; } = new();

    /// <summary>
    /// Las listas se dejan vacías arriba a propósito: el lector de
    /// configuración de .NET AGREGA a una lista que ya trae valores en vez de
    /// reemplazarla. Aquí se ponen los valores de siempre solo si el archivo
    /// no trajo nada.
    /// </summary>
    /// <summary>Agrega una categoría de error si no existe, antes de DJ_CERRADA.</summary>
    private void AsegurarCategoria(string nombre, params string[] palabras)
    {
        if (CategoriasError.Any(c => string.Equals(c.Nombre, nombre, StringComparison.OrdinalIgnoreCase))) return;
        var nueva = new CategoriaError { Nombre = nombre, Palabras = palabras.ToList() };
        var i = CategoriasError.FindIndex(c => string.Equals(c.Nombre, "DJ_CERRADA", StringComparison.OrdinalIgnoreCase));
        if (i >= 0) CategoriasError.Insert(i, nueva); else CategoriasError.Add(nueva);
    }

    /// <summary>Agrega palabras que falten a una categoría que ya existe.</summary>
    private void AsegurarPalabras(string nombre, params string[] palabras)
    {
        var cat = CategoriasError.FirstOrDefault(c => string.Equals(c.Nombre, nombre, StringComparison.OrdinalIgnoreCase));
        if (cat is null) return;
        foreach (var p in palabras)
            if (!cat.Palabras.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) cat.Palabras.Add(p);
    }

    public void CompletarValoresPorOmision()
    {
        if (JobsSinPlano.Count == 0) JobsSinPlano.AddRange(new[] { "NULL", "PASS" });
        if (JobsMostrarSinPlano.Count == 0) JobsMostrarSinPlano.Add("PASS");
        if (EncabezadosComponentes.Count == 0) EncabezadosComponentes.AddRange(new[] { "Component", "Description" });
        if (PalabrasPintura.Count == 0)
            PalabrasPintura.AddRange(new[] { "POWDER PAINT", "PAINT", "PINTURA", "COATING", "POWDER" });
        if (EstacionesConVentana.Count == 0) EstacionesConVentana.AddRange(new[] { 1, 2 });
        if (BotonesBuscar.Count == 0)
        {
            BotonesBuscar["Planos Transnorm"] = new() { "Buscar plano", "Buscar" };
            BotonesBuscar["*"] = new() { "Buscar" };
        }
        if (BotonesPlano.Count == 0)
        {
            BotonesPlano["Planos Transnorm"] = new() { "Ver Plano", "Ver plano", "Ver Plano a detalle" };
            BotonesPlano["*"] = new() { "Ver Plano a detalle", "Ver Plano" };
        }
        if (CategoriasError.Count == 0)
        {
            CategoriasError.Add(new CategoriaError
            {
                Nombre = "DJ_UNRELEASED",
                Palabras = new() { "unreleased", "not released", "no liberad", "sin liberar", "no esta liberad" }
            });
            CategoriasError.Add(new CategoriaError
            {
                Nombre = "DJ_CERRADA",
                Palabras = new() { "cerrada", "cerrado", "closed", "complete", "completa" }
            });
        }
        // Estas dos se agregan aunque el appsettings.json (viejo) no las
        // traiga. Van ANTES de DJ_CERRADA: "failed closed" contiene "closed".
        AsegurarCategoria("DJ_CANCELADA", "cancelled", "canceled", "cancelada", "cancelado");
        AsegurarCategoria("DJ_FAILED_CLOSE", "failed close", "failed to close", "falla de cierre", "fallo al cerrar", "cierre fallido");
        // "Complete" se muestra como DJ completa (categoría DJ_CERRADA)
        AsegurarPalabras("DJ_CERRADA", "complete", "completa");
        if (string.IsNullOrWhiteSpace(PestanaRespaldo)) PestanaRespaldo = null;
        if (string.IsNullOrWhiteSpace(TableroHostFijo)) TableroHostFijo = null;
        JobsSinPlano = JobsSinPlano.Select(j => j.Trim().ToUpperInvariant()).ToList();
        JobsMostrarSinPlano = JobsMostrarSinPlano.Select(j => j.Trim().ToUpperInvariant()).ToList();
        TiposCampos = new Dictionary<string, string>(TiposCampos, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Ruta absoluta relativa a la carpeta del programa.</summary>
    public static string Ruta(string relativa) =>
        Path.IsPathRooted(relativa) ? relativa : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, relativa));
}

/// <summary>
/// Pantalla de etiquetas: a qué sistema se manda la orden de impresión y
/// con qué datos. Va en appsettings.json dentro de "Monitor" como "Etiquetas".
/// </summary>
public sealed class ConfigEtiquetas
{
    public bool Habilitado { get; set; } = true;

    /// <summary>
    /// Dirección del sistema que imprime (la página del compañero). Si el
    /// appsettings.json no la trae, se usa esta. Escrita VACÍA ("Url": "") =
    /// modo SIMULADO: todo funciona igual pero la orden solo se anota en el
    /// registro, no se imprime nada.
    /// </summary>
    public string Url { get; set; } = "https://hich.honeywell.com/MES/api/mesdata/printlabel";
    public string Metodo { get; set; } = "POST";
    /// <summary>
    /// true = manda las credenciales de Windows del usuario que corre el
    /// monitor (por si el servicio usa autenticación de Windows).
    /// </summary>
    public bool UsarCredencialesWindows { get; set; } = true;
    /// <summary>Encabezados extra para el servicio (p. ej. una clave: "X-Api-Key": "...").</summary>
    public Dictionary<string, string> Encabezados { get; set; } = new();
    public double TimeoutSegundos { get; set; } = 15;

    /// <summary>IP de la impresora de cada estación ("1": "10.105.68.117").</summary>
    public Dictionary<string, string> Impresoras { get; set; } = new();
    public string ImpresoraPorOmision { get; set; } = "10.105.68.117";

    /// <summary>
    /// Forma del JSON que se manda por cada DJ. Viene de "Plantilla" en
    /// appsettings.json (se lee aparte, ver Etiquetas/PlantillaOrden.cs,
    /// porque la configuración normal no respeta números ni objetos).
    /// </summary>
    public System.Text.Json.Nodes.JsonObject PlantillaOrden { get; set; } = PlanosHich.Etiquetas.PlantillaOrden.PorOmision();

    /// <summary>Archivo con los EID autorizados (columnas eid,nombre).</summary>
    public string ArchivoEids { get; set; } = "eids_autorizados.csv";
    /// <summary>Forma de un EID. Hoy: H + 6 dígitos (H640768).</summary>
    public string FormatoEid { get; set; } = @"^H\d{6}$";
    /// <summary>true = "No imprimir" también pide escanear el EID.</summary>
    public bool EidParaNoImprimir { get; set; }

    /// <summary>Tope de etiquetas por DJ, para atrapar un número mal capturado.</summary>
    public int MaxPiezas { get; set; } = 500;
    /// <summary>
    /// true = en la pantalla de etiquetas el operador puede cambiar las
    /// piezas que trae el carrier (QTY del PLC) antes de imprimir; en un
    /// consolidado la suma ya no tiene que dar el total del PLC. Cada cambio
    /// queda en el registro. false = se imprime lo que dice el PLC.
    /// </summary>
    public bool PermitirCambiarPiezas { get; set; } = false;
    /// <summary>
    /// Si el carrito pasa por el reader 13 (no se descargó en la estación 1)
    /// sin que nadie decidiera, se quita solo de la fila de la estación 1.
    /// </summary>
    public bool SaltarSiSigueDeLargo { get; set; } = true;
    /// <summary>
    /// Si llega otro carrito a la estación y nadie imprimió ni eligió "No
    /// imprimir" para el que está en pantalla, ese sale de la fila (queda en
    /// el registro como SALTADO). Así la pantalla siempre muestra el carrito
    /// que está en la estación. false = fila con candado (esperan en orden).
    /// </summary>
    public bool SaltarSiLlegaOtro { get; set; } = true;
    public int MaxEnFila { get; set; } = 50;
    /// <summary>Estaciones que abren su ventana de etiquetas EN ESTA PC.</summary>
    public List<int> EstacionesConVentana { get; set; } = new();

    public string ImpresoraDe(int estacion) =>
        Impresoras.TryGetValue(estacion.ToString(), out var ip) && !string.IsNullOrWhiteSpace(ip)
            ? ip.Trim()
            : ImpresoraPorOmision;
}

/// <summary>Base "conveyor" (PostgreSQL) de donde se leen los carritos con FuenteCarritos = "base".</summary>
public sealed class ConfigBase
{
    public string Servidor { get; set; } = "";
    public int Puerto { get; set; } = 5432;
    public string Nombre { get; set; } = "conveyor";
    /// <summary>Usuario de solo lectura (kpi_reader ya puede leer carriers_conveyor).</summary>
    public string Usuario { get; set; } = "kpi_reader";
    public string Contrasena { get; set; } = "";
    /// <summary>
    /// Si la tabla lleva más de estos minutos sin ningún cambio, se avisa en el
    /// log (quizá se detuvo Carritos_Monitor_pg.py). 0 = no avisar.
    /// </summary>
    public double MinutosAvisoSinCambios { get; set; } = 15;
}

public sealed class CategoriaError
{
    public string Nombre { get; set; } = "";
    public List<string> Palabras { get; set; } = new();
}
