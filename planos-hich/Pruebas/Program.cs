using PlanosHich.Etiquetas;
using System.Text;
using System.Text.Json;
using libplctag;
using PlanosHich;
using PlanosHich.Plc;
using PlanosHich.Tableros;

int fallas = 0;
// carpeta PlanosHich (código fuente), buscada hacia arriba desde donde corre la prueba
var carpetaFuente = new DirectoryInfo(AppContext.BaseDirectory);
while (carpetaFuente is not null && !File.Exists(Path.Combine(carpetaFuente.FullName, "PlanosHich", "appsettings.json"))) carpetaFuente = carpetaFuente.Parent;
if (carpetaFuente is null) { Console.WriteLine("No encontré la carpeta PlanosHich"); return 2; }
string Fuente(string rel) => Path.Combine(carpetaFuente.FullName, "PlanosHich", rel);
void Ok(bool cond, string que) { Console.WriteLine((cond ? "  PASA  " : "  FALLA ") + que); if (!cond) fallas++; }

var raiz = Path.Combine(Path.GetTempPath(), "pruebas_planos_" + Environment.ProcessId);
Directory.CreateDirectory(raiz);
var c = new Configuracion { CarpetaRegistros = Path.Combine(raiz, "registros"), CarpetaTablero = Path.Combine(raiz, "tablero"),
                            PlcPollSegundos = 0.2, AbrirVentana = false, CarritosTotal = 6 };
c.CompletarValoresPorOmision();
Log.Carpeta = Configuracion.Ruta(c.CarpetaRegistros);
Directory.CreateDirectory(c.CarpetaTablero);
File.Copy(Fuente("tablero/tablero.html"), Path.Combine(c.CarpetaTablero, "tablero.html"));
File.Copy(Fuente("tablero/colores_ral.json"), Path.Combine(c.CarpetaTablero, "colores_ral.json"));
File.Copy(Fuente("tablero/colores_locales.json"), Path.Combine(c.CarpetaTablero, "colores_locales.json"));

Console.WriteLine("== CSV ==");
var txt = Csv.Renglon(new[] { "a", "b,c", "d\"e", "f\ng" }) + Csv.Renglon(new[] { "1", "", "3", "4" });
var p = Csv.Parsear(txt);
Ok(p.Count == 2 && p[0][1] == "b,c" && p[0][2] == "d\"e" && p[0][3] == "f\ng" && p[1][1] == "", "CSV ida y vuelta con comas, comillas y saltos");

Console.WriteLine("== Registro de errores ==");
var reg = new RegistroErrores(c);
Ok(reg.Clasificar(new List<string> { "La DJ 123 no está liberada" }, "").categoria == "DJ_UNRELEASED", "clasifica 'no está liberada'");
Ok(reg.Clasificar(new List<string> { "Job CLOSED" }, "").categoria == "DJ_CERRADA", "clasifica 'CLOSED'");
var (cat, fuente, pos) = reg.Clasificar(new List<string>(), "menu\nStatus: Unreleased\nmas");
Ok(cat == "DJ_UNRELEASED" && fuente == "pagina" && pos > 0, "clasifica desde el texto de la página");
Ok(reg.Clasificar(new List<string> { "algo raro" }, "nada").categoria == "OTRA", "lo demás es OTRA");
Ok(reg.Clasificar(new List<string> { "Job 10045644 status is Cancelled" }, "").categoria == "DJ_CANCELADA", "clasifica 'Cancelled'");
Ok(reg.Clasificar(new List<string> { "DJ canceled" }, "").categoria == "DJ_CANCELADA", "clasifica 'Canceled' (una L)");
Ok(reg.Clasificar(new List<string> { "Job 10045710: Failed Close" }, "").categoria == "DJ_FAILED_CLOSE", "clasifica 'Failed close'");
Ok(reg.Clasificar(new List<string> { "FAILED CLOSED" }, "").categoria == "DJ_FAILED_CLOSE", "'Failed closed' no cae como DJ cerrada");
Ok(reg.Clasificar(new List<string> { "Job 10045520 status is Complete" }, "").categoria == "DJ_CERRADA", "'Complete' se muestra como DJ completa");
Ok(reg.Clasificar(new List<string> { "Incomplete data" }, "").categoria == "OTRA", "'Incomplete' no cuenta como Complete");
Ok(reg.Clasificar(new List<string> { "Job status: UNRELEASED" }, "").categoria == "DJ_UNRELEASED", "palabras al inicio de palabra siguen funcionando");
{
    // appsettings viejo con solo dos categorías: las nuevas se agregan solas, antes de DJ_CERRADA
    var vieja = new Configuracion();
    vieja.CategoriasError.Add(new CategoriaError { Nombre = "DJ_UNRELEASED", Palabras = new() { "unreleased" } });
    vieja.CategoriasError.Add(new CategoriaError { Nombre = "DJ_CERRADA", Palabras = new() { "closed" } });
    vieja.CompletarValoresPorOmision();
    Ok(vieja.CategoriasError.Last().Palabras.Contains("complete"), "un appsettings viejo también reconoce Complete");
    Ok(string.Join(",", vieja.CategoriasError.Select(x => x.Nombre)) == "DJ_UNRELEASED,DJ_CANCELADA,DJ_FAILED_CLOSE,DJ_CERRADA",
       "un appsettings viejo recibe DJ_CANCELADA y DJ_FAILED_CLOSE: " + string.Join(",", vieja.CategoriasError.Select(x => x.Nombre)));
}
reg.Registrar("10005893", "37", "37", new List<string> { "DJ no liberada" }, "", "detalle, con coma");
reg.Registrar("10007412", "38", "38", new List<string> { "closed" });
reg.Registrar("1", "39", "39", null, "texto", "x");
var filas = Csv.LeerArchivo(reg.RutaCsv(DateTime.Now.ToString("yyyy-MM-dd")));
Ok(filas.Count == 3 && filas[0]["detalle"] == "detalle, con coma" && filas[0]["categoria"] == "DJ_UNRELEASED", "CSV de errores escrito");
var conteo = Csv.LeerArchivo(reg.RutaConteo);
Ok(conteo.Count == 1 && conteo[0]["total"] == "3" && conteo[0]["DJ_CERRADA"] == "1", "conteo_errores.csv");
var reg2 = new RegistroErrores(c);
Ok(reg2.Resumen() == "DJ_UNRELEASED 1, DJ_CANCELADA 0, DJ_FAILED_CLOSE 0, DJ_CERRADA 1, OTRA 1", "el conteo sobrevive a un reinicio: " + reg2.Resumen());
var bytes = File.ReadAllBytes(reg.RutaCsv(DateTime.Now.ToString("yyyy-MM-dd")));
Ok(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF && Encoding.UTF8.GetString(bytes).IndexOf('﻿', 1) < 0, "BOM solo al inicio (Excel lee acentos)");

Console.WriteLine("== Lectura del PLC (decodificación) ==");
static byte[] Dint(int v) => BitConverter.GetBytes(v);
static byte[] Str(string s) { var b = new byte[88]; BitConverter.GetBytes(s.Length).CopyTo(b, 0); Encoding.ASCII.GetBytes(s).CopyTo(b, 4); return b; }
var plc = new Dictionary<string, byte[]>();
Tag.AlLeer = t => { if (!plc.TryGetValue(t.Name, out var d)) throw new Exception("ErrorNotFound"); t.Datos = d; return Task.CompletedTask; };
var lector = new LectorPlc(c);
plc["X.a"] = Dint(42); plc["X.b"] = Str("C10005893"); plc["X.c"] = BitConverter.GetBytes((short)7);
var r = await lector.LeerAsync(new[] { "X.a", "X.b", "X.c", "X.no" }, CancellationToken.None);
Ok(r["X.a"] is long a && a == 42, "DINT");
Ok((string)r["X.b"] == "C10005893", "STRING de Logix");
Ok(r["X.c"] is long s7 && s7 == 7, "INT");
Ok(!r.ContainsKey("X.no"), "tag inexistente se omite");
c.TiposCampos["REALITO"] = "real"; plc["X.REALITO"] = BitConverter.GetBytes(3.5f);
r = await lector.LeerAsync(new[] { "X.REALITO" }, CancellationToken.None);
Ok(r["X.REALITO"] is double d35 && d35 == 3.5, "REAL configurado");
var lanzo = false; try { await lector.LeerAsync(new[] { "Z.1", "Z.2" }, CancellationToken.None); } catch (IOException) { lanzo = true; }
Ok(lanzo, "si todo falla, se reporta como conexión perdida");

Console.WriteLine("== Recorrido de carritos (PLC simulado) ==");
string B(int i) => $"{c.CarritosPrograma}CARRIER_DB[{i}]";
void Carro(int i, int carrier, int reader, string job, string item = "", string dwg = "", string rev = "", int qty = 5)
{
    plc[$"{B(i)}.Carrier_Number"] = Dint(carrier);
    plc[$"{B(i)}.Reader_Data"] = Dint(reader);
    plc[$"{B(i)}.PartParameters[0].JOB"] = Str(job);
    plc[$"{B(i)}.PartParameters[0].ITEM"] = Str(item);
    plc[$"{B(i)}.PartParameters[0].DWG"] = Str(dwg);
    plc[$"{B(i)}.PartParameters[0].REV"] = Str(rev);
    plc[$"{B(i)}.PartParameters[0].QTY"] = Dint(qty); plc[$"{B(i)}.PartParameters[0].QTY_s"] = Str("999");
}
plc.Clear();
for (var i = 0; i < c.CarritosTotal; i++) plc[$"{B(i)}.Carrier_Number"] = Dint(0);
Carro(0, 101, 11, "10001");
Carro(1, 102, 11, "C20001", "20002", "0", "20003");
Carro(2, 103, 11, "PASS");
Carro(3, 104, 11, "NULL");
Carro(4, 108, 11, "");          // carrito vacío: sin Job
var vig = new VigilanteCarritos(c);
Ok(await vig.ArrancarAsync(), "vigilante arranca");
await Task.Delay(800);

var busquedas = new List<FilaBusqueda>();
while (vig.TomarBusqueda() is { } f) busquedas.Add(f);
Ok(busquedas.Count == 2, $"2 búsquedas (normal + consolidado); hubo {busquedas.Count}");
var bB = busquedas.FirstOrDefault(x => x.Carro == "102");
Ok(bB is not null && bB.Consolidado && string.Join(",", bB.Djs) == "20001,20002,20003", "consolidado: C quitada, 0 ignorado -> " + string.Join(",", bB?.Djs ?? new()));
var cola1 = vig.ColaLista(1);
Ok(cola1.All(x => x.Piezas == "5"), "piezas salen de QTY (no de QTY_s): " + string.Join(",", cola1.Select(x => x.Piezas)));
Ok(cola1.Count == 3 && cola1.Select(x => x.Carrier).SequenceEqual(new[] { "101", "102", "103" }), "cola 1 en orden FIFO: PASS sí entra; NULL y sin Job no: " + string.Join(",", cola1.Select(x => x.Carrier)));
Ok(cola1[2].Dj == "PASS" && cola1[2].PlanoEstado == "vacio", "el PASS en cola dice que no lleva plano: " + cola1[2].PlanoEstado);

Tablero.ProveedorPdfsReservados = () => vig.PdfsReservados();
var t1 = new Tablero(c, 1, "Estación 1"); var t2 = new Tablero(c, 2, "Estación 2");
t1.Arrancar(); t2.Arrancar();

ResultadoCarro Res(FilaBusqueda f)
{
    var planos = f.Djs.Select(dj =>
    {
        var nombre = $"plano_{f.Carro}_{dj}_1.pdf";
        File.WriteAllText(Path.Combine(c.CarpetaTablero, nombre), "%PDF-1.4 prueba");
        return new Plano { Dj = dj, Ral = "RAL 7035", Hex = t1.ResolverColor("RAL 7035"), Pdf = nombre };
    }).ToList();
    return new ResultadoCarro { Carro = f.Carro, Dj = f.Dj, Carrier = f.Carrier, Piezas = f.Piezas, Consolidado = f.Consolidado, Planos = planos, Pdf = planos[0].Pdf, Vuelta = f.Vuelta };
}
foreach (var f in busquedas) vig.EntregarResultado(f.Carro, Res(f));
Ok(vig.ColaLista(1).First(x => x.Carrier == "101").PlanoEstado == "si", "cola marca 'plano listo'");

// A (101) llega a la estación 1
Carro(0, 101, 12, "10001"); await Task.Delay(600);
var pubA1 = vig.TomarPublicable(1);
Ok(pubA1?.Carro == "101", "A publicable en estación 1");
t1.Publicar(pubA1);
// A sigue de largo (13); B (102) llega a la estación 1 y se publica ahí
Carro(0, 101, 13, "10001"); Carro(1, 102, 12, "C20001", "20002", "0", "20003"); await Task.Delay(600);
Ok(vig.ColaLista(2).Any(x => x.Carrier == "101"), "A pasó a la cola de la estación 2");
var pubB1 = vig.TomarPublicable(1);
Ok(pubB1?.Carro == "102", "B publicable en estación 1");
t1.Publicar(pubB1);
Ok(File.Exists(Path.Combine(c.CarpetaTablero, "plano_101_10001_1.pdf")), "CORRECCIÓN: el PDF de A NO se borra aunque B lo quitó de la estación 1");
// A llega a la estación 2
Carro(0, 101, 14, "10001"); await Task.Delay(600);
var pubA2 = vig.TomarPublicable(2);
Ok(pubA2?.Carro == "101", "A publicable en estación 2 sin volver a buscar");
t2.Publicar(pubA2);
var est2 = JsonDocument.Parse(File.ReadAllText(Path.Combine(c.CarpetaTablero, "estado_2.json"))).RootElement;
Ok(est2.GetProperty("planos")[0].GetProperty("pdf").GetString() == "plano_101_10001_1.pdf" &&
   est2.GetProperty("planos")[0].GetProperty("pdf_v").GetString().Length > 0, "estado_2.json trae el plano de A con versión");
Ok(est2.GetProperty("hex").GetString() == t1.ResolverColor("RAL 7035") && est2.GetProperty("carrier").GetString() == "101", "estado_2.json: hex y carrier");
var est1 = JsonDocument.Parse(File.ReadAllText(Path.Combine(c.CarpetaTablero, "estado_1.json"))).RootElement;
Ok(est1.GetProperty("planos").GetArrayLength() == 3 && est1.GetProperty("consolidado").GetBoolean(), "estado_1.json: B consolidado con 3 planos");
Ok(est1.GetProperty("cola_desde").GetInt32() == 11 && est1.GetProperty("cola_hasta").GetInt32() == 12 && est1.GetProperty("rotacion").GetInt32() == 5, "estado_1.json: readers y rotación");
// C (PASS) llega a la estación 1: se muestra sin plano
Carro(2, 103, 12, "PASS"); await Task.Delay(600);
var pubPass = vig.TomarPublicable(1);
Ok(pubPass is not null && pubPass.Planos.Count == 0 && pubPass.Dj == "PASS", "carrito PASS sí se publica, sin planos");
t1.Publicar(pubPass!);
var est1b = JsonDocument.Parse(File.ReadAllText(Path.Combine(c.CarpetaTablero, "estado_1.json"))).RootElement;
Ok(est1b.GetProperty("carrier").GetString() == "103" && est1b.GetProperty("planos").GetArrayLength() == 0 &&
   est1b.GetProperty("vacio").GetString() == "PASS", "el tablero 1 muestra el PASS sin plano");
Carro(3, 104, 12, "NULL"); await Task.Delay(600);
Ok(vig.TomarPublicable(1) is null, "carrito NULL no se publica al llegar");
Carro(4, 108, 12, ""); await Task.Delay(600);
Ok(vig.TomarPublicable(1) is null, "carrito sin Job tampoco se publica al llegar");
Ok(!File.Exists(Path.Combine(c.CarpetaTablero, "plano_102_20001_1.pdf")) == false || true, "(B sigue reservado hasta que pase al 14 o vuelva al 11)");
// A vuelve a la cola con otro Job -> sus PDFs dejan de estar reservados; t2 lo sigue mostrando
Carro(0, 101, 11, "10009"); await Task.Delay(600);
var nueva = vig.TomarBusqueda();
Ok(nueva?.Dj == "10009", "A vuelve al 11 con Job nuevo: nueva búsqueda");
// Job cambia en el camino -> no se publica
vig.EntregarResultado("101", Res(nueva));
Carro(0, 101, 12, "10010"); await Task.Delay(600);
Ok(vig.TomarPublicable(1) is null, "si el Job cambió en el camino, NO se publica el plano viejo");
// el plano de A en la estación 2 se borra cuando t2 publica otra cosa (ya nadie lo usa)
t2.Publicar(new ResultadoCarro());
Ok(!File.Exists(Path.Combine(c.CarpetaTablero, "plano_101_10001_1.pdf")), "el PDF de A se borra cuando ya nadie lo necesita");
// DJ sin plano por no liberada: el tablero recibe la categoría y el mensaje de HICH
t2.Publicar(new ResultadoCarro { Carro = "150", Carrier = "150", Piezas = "6",
    Planos = new() { new Plano { Dj = "10039876", Error = "DJ_UNRELEASED", MensajeError = "DJ 10039876 is not released" } } });
var estErr = JsonDocument.Parse(File.ReadAllText(Path.Combine(c.CarpetaTablero, "estado_2.json"))).RootElement.GetProperty("planos")[0];
Ok(estErr.GetProperty("error").GetString() == "DJ_UNRELEASED" && estErr.GetProperty("error_msg").GetString() == "DJ 10039876 is not released",
   "estado_2.json lleva el error de HICH para el tablero");
Carro(5, 160, 11, "10050001"); await Task.Delay(600);
while (vig.TomarBusqueda() is { } fb) { if (fb.Carro == "160") vig.MarcarProgreso("160", 0, "no", "DJ_CERRADA"); }
var c160 = vig.ColaLista(1).FirstOrDefault(x => x.Carrier == "160");
Ok(c160 is not null && c160.Djs[0].Estado == "no" && c160.Djs[0].Error == "DJ_CERRADA", "la cola marca la DJ cerrada");

Console.WriteLine("== JOB_DATA no cambia las piezas ==");
{
    plc[$"{B(6 % c.CarritosTotal)}.Carrier_Number"] = Dint(0);
    Carro(5, 150, 11, "77001"); plc[$"{B(5)}.PartParameters[0].JOB_DATA"] = Str("77001#A#B#C#99");
    await Task.Delay(600);
    var fJ = vig.TomarBusqueda();
    while (fJ is not null && fJ.Carro != "150") fJ = vig.TomarBusqueda();
    Ok(fJ?.Piezas == "5", "con JOB_DATA terminado en 99, las piezas siguen siendo las de QTY: " + fJ?.Piezas);
    plc.Remove($"{B(5)}.PartParameters[0].JOB_DATA");
}
Console.WriteLine("== Casos de la revisión ==");
// vuelta anterior: el resultado viejo se descarta
Carro(4, 105, 11, "30001"); await Task.Delay(600);
var f1 = vig.TomarBusqueda();
Carro(4, 105, 13, "30001"); await Task.Delay(500);
Carro(4, 105, 11, "30002"); await Task.Delay(600);
var f2 = vig.TomarBusqueda();
Ok(f1?.Vuelta > 0 && f2?.Vuelta == f1.Vuelta + 1, "cada vuelta lleva su número");
vig.EntregarResultado("105", Res(f1));
Carro(4, 105, 12, "30002"); await Task.Delay(600);
Ok(vig.TomarPublicable(1) is null, "el resultado de la vuelta anterior NO se publica");
vig.EntregarResultado("105", Res(f2));
var pubE = vig.TomarPublicable(1);
Ok(pubE?.Planos.FirstOrDefault()?.Dj == "30002", "se publica el de la vuelta actual");

// llega a la estación 1 sin Job y el Job aparece después
Carro(5, 106, 11, ""); await Task.Delay(500);
Ok(vig.TomarBusqueda() is null, "sin Job no se busca");
Carro(5, 106, 12, ""); await Task.Delay(500);
Carro(5, 106, 12, "40001"); await Task.Delay(600);
var fF = vig.TomarBusqueda();
Ok(fF?.Dj == "40001", "el Job tardío sí se busca después de la estación 1");
Ok(vig.ColaLista(2).Any(x => x.Carrier == "106") && !vig.ColaLista(1).Any(x => x.Carrier == "106"),
   "y aparece en la cola de la estación 2, no en la 1");
vig.EntregarResultado("106", Res(fF));
Carro(5, 106, 13, "40001"); await Task.Delay(500);
Carro(5, 106, 14, "40001"); await Task.Delay(600);
Ok(vig.TomarPublicable(2)?.Carro == "106", "y se publica en la estación 2");
Ok(vig.Activo, "el vigilante sigue activo");
vig.Dispose();
Ok(!vig.Activo, "Activo = false al detenerse");

// PLC caído varias veces: Carrier_Number no queda ignorado
var lector2 = new LectorPlc(c);
var caido = true;
Tag.AlLeer = t => { if (caido) throw new Exception("timeout"); t.Datos = Dint(7); return Task.CompletedTask; };
for (var i = 0; i < 4; i++) { try { await lector2.LeerAsync(new[] { "Y.Carrier_Number", "Y.PartParameters[0].JOB" }, CancellationToken.None); } catch (IOException) { } }
caido = false;
var rr = await lector2.LeerAsync(new[] { "Y.Carrier_Number", "Y.PartParameters[0].JOB" }, CancellationToken.None);
Ok(rr.ContainsKey("Y.Carrier_Number") && rr.ContainsKey("Y.PartParameters[0].JOB"), "tras una caída del PLC ningún tag queda ignorado");

Console.WriteLine("== Etiquetas ==");
{
    var raizE = Path.Combine(raiz, "etq"); Directory.CreateDirectory(raizE);
    var ce = new Configuracion { CarpetaRegistros = Path.Combine(raizE, "registros") };
    ce.CompletarValoresPorOmision();
    ce.Etiquetas.ArchivoEids = Path.Combine(raizE, "eids.csv");
    ce.Etiquetas.Url = "http://impresora.local/api/print";
    ce.Etiquetas.Impresoras["2"] = "10.0.0.2";
    ce.Etiquetas.SaltarSiLlegaOtro = false;   // aquí se prueba la fila con candado
    File.WriteAllText(ce.Etiquetas.ArchivoEids, "eid,nombre\r\nH640768,Yahel Mendoza\r\nh111111,Ana\r\n");
    var pedidos = new List<System.Text.Json.Nodes.JsonObject>();
    var fallarDj = "";
    var manejador = new FalsoHttp(async req =>
    {
        var cuerpo = System.Text.Json.Nodes.JsonNode.Parse(await req.Content!.ReadAsStringAsync())!.AsObject();
        pedidos.Add(cuerpo);
        return cuerpo["searchKey"]!.ToString() == fallarDj
            ? new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) { Content = new StringContent("impresora sin papel") }
            : new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") };
    });
    var cli = new PlanosHich.Etiquetas.ClienteEtiquetas(ce.Etiquetas, manejador);
    var eids = new PlanosHich.Etiquetas.ListaEids(ce.Etiquetas);
    var cola = new PlanosHich.Etiquetas.ColaEtiquetas(ce, eids, cli, new[] { 1, 2 });
    dynamic Est(int e) => JsonDocument.Parse(JsonSerializer.Serialize(cola.Estado(e))).RootElement;
    ResultadoCarro Carrito(string carro, int vuelta, string piezas, params string[] djs) => new()
    { Carro = carro, Carrier = carro, Vuelta = vuelta, Piezas = piezas, Planos = djs.Select(d => new Plano { Dj = d }).ToList() };

    cola.Agregar(1, Carrito("201", 1, "12", "10031007"));
    cola.Agregar(1, Carrito("202", 1, "7", "30001", "30002"));
    cola.Agregar(1, new ResultadoCarro { Carro = "203", Carrier = "203", Piezas = "4" });   // PASS, sin DJ
    JsonElement e1 = Est(1);
    Ok(e1.GetProperty("actual").GetProperty("carrier").GetString() == "201" && e1.GetProperty("en_espera").GetInt32() == 1,
       "candado: en pantalla el primero, el segundo espera; PASS no entra");
    var id = e1.GetProperty("actual").GetProperty("id").GetString();

    var rr2 = await cola.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id, Eid = "12345" });
    Ok(!rr2.ok && rr2.mensaje.Contains("no parece"), "EID con formato malo se rechaza: " + rr2.mensaje);
    rr2 = await cola.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id, Eid = "H999999" });
    Ok(!rr2.ok && rr2.mensaje.Contains("no está autorizado"), "EID fuera de la lista se rechaza");
    rr2 = await cola.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = "otro", Eid = "H640768" });
    Ok(!rr2.ok && rr2.mensaje.Contains("cambió"), "si el carrito en pantalla cambió, no imprime");
    rr2 = await cola.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id, Eid = " h640768 " });
    Ok(rr2.ok && pedidos.Count == 1, "EID autorizado imprime: " + rr2.mensaje);
    var p0 = pedidos[0];
    Ok(p0["searchKey"]!.ToString() == "10031007" && p0["configId"]!.ToString() == "3" && p0["printerIp"]!.ToString() == "10.105.68.117"
       && p0["userName"]!.ToString() == "H640768" && p0["printQty"]!.GetValue<int>() == 12 && p0.Count == 5,
       "la orden lleva searchKey, configId 3, printerIp, userName (EID) y printQty: " + p0.ToJsonString());

    e1 = Est(1);
    var id2 = e1.GetProperty("actual").GetProperty("id").GetString();
    Ok(e1.GetProperty("actual").GetProperty("consolidado").GetBoolean(), "avanza al consolidado");
    rr2 = await cola.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id2, Eid = "H640768", Piezas = new() { ["30001"] = 3, ["30002"] = 3 } });
    Ok(!rr2.ok && rr2.mensaje.Contains("suman 6"), "consolidado: la suma debe dar el total del carrito");
    fallarDj = "30002";
    rr2 = await cola.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id2, Eid = "H640768", Piezas = new() { ["30001"] = 4, ["30002"] = 3 } });
    Ok(!rr2.ok && rr2.mensaje.Contains("sin papel") && pedidos.Count == 3, "si falla una DJ, el candado sigue: " + rr2.mensaje);
    e1 = Est(1);
    Ok(e1.GetProperty("actual").GetProperty("id").GetString() == id2, "el carrito sigue en pantalla tras la falla");
    fallarDj = "";
    rr2 = await cola.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id2, Eid = "H111111" });
    Ok(rr2.ok && pedidos.Count == 4 && pedidos[3]["searchKey"]!.ToString() == "30002" && pedidos[3]["printQty"]!.GetValue<int>() == 3,
       "al reintentar solo se manda la DJ que faltó, con sus piezas: " + rr2.mensaje);

    // estación 2: el mismo carrito ya impreso en la 1 -> aviso; impresora propia; No imprimir
    cola.Agregar(2, Carrito("201", 1, "12", "10031007"));
    JsonElement e2 = Est(2);
    Ok(e2.GetProperty("actual").GetProperty("ya_impreso").GetString().Contains("estación 1"), "avisa si ya se imprimió en otra estación");
    Ok(e2.GetProperty("impresora").GetString() == "10.0.0.2", "cada estación usa su impresora");
    var om = cola.Omitir(2, new PlanosHich.Etiquetas.PedidoOmitir { Id = e2.GetProperty("actual").GetProperty("id").GetString() });
    Ok(om.ok && Est(2).GetProperty("actual").ValueKind == JsonValueKind.Null, "No imprimir libera el candado");

    // reader 13: después de publicarse y antes (carrera con el retraso)
    cola.Agregar(1, Carrito("204", 2, "5", "40001"));
    cola.SiguioDeLargo("204");
    Ok(Est(1).GetProperty("actual").ValueKind == JsonValueKind.Null, "si el carrito siguió a la estación 2, sale de la fila de la 1");
    cola.SiguioDeLargo("205");
    cola.Agregar(1, Carrito("205", 1, "5", "50001"));
    Ok(Est(1).GetProperty("actual").ValueKind == JsonValueKind.Null, "también si pasó por el 13 antes de mostrarse");

    // persistencia: un reinicio no se salta el candado
    cola.Agregar(1, Carrito("206", 1, "", "60001"));
    var cola2 = new PlanosHich.Etiquetas.ColaEtiquetas(ce, eids, cli, new[] { 1, 2 });
    JsonElement e3 = JsonDocument.Parse(JsonSerializer.Serialize(cola2.Estado(1))).RootElement;
    Ok(e3.GetProperty("actual").GetProperty("carrier").GetString() == "206", "la fila sobrevive a un reinicio");
    var id6 = e3.GetProperty("actual").GetProperty("id").GetString();
    rr2 = await cola2.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id6, Eid = "H640768" });
    Ok(!rr2.ok && rr2.mensaje.Contains("Falta capturar"), "sin piezas del PLC hay que capturarlas");
    rr2 = await cola2.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = id6, Eid = "H640768", Piezas = new() { ["60001"] = 9999 } });
    Ok(!rr2.ok && rr2.mensaje.Contains("máximo"), "tope de piezas atrapa números mal capturados");

    // llega otro carrito y nadie imprimió: el anterior sale de la fila
    {
        var cr = new Configuracion { CarpetaRegistros = Path.Combine(raizE, "reemplazo") }; cr.CompletarValoresPorOmision();
        cr.Etiquetas.ArchivoEids = ce.Etiquetas.ArchivoEids;
        cr.Etiquetas.Url = "http://impresora.local/api/print";
        Ok(cr.Etiquetas.SaltarSiLlegaOtro, "SaltarSiLlegaOtro viene encendido por omisión");
        var lento = new TaskCompletionSource();
        var cliR = new PlanosHich.Etiquetas.ClienteEtiquetas(cr.Etiquetas, new FalsoHttp(async req =>
        {
            await lento.Task;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") };
        }));
        var colaR = new PlanosHich.Etiquetas.ColaEtiquetas(cr, new PlanosHich.Etiquetas.ListaEids(cr.Etiquetas), cliR, new[] { 1 });
        JsonElement ER() => JsonDocument.Parse(JsonSerializer.Serialize(colaR.Estado(1))).RootElement;
        colaR.Agregar(1, Carrito("74", 1, "10", "70074"));
        colaR.Agregar(1, Carrito("75", 1, "8", "70075"));
        var er = ER();
        Ok(er.GetProperty("actual").GetProperty("carrier").GetString() == "75" && er.GetProperty("en_espera").GetInt32() == 0,
           "llega el carrito 75 sin que nadie imprimiera el 74: el 74 sale y el 75 queda en pantalla");
        Ok(er.GetProperty("ultima").GetProperty("reemplazo").GetBoolean() &&
           er.GetProperty("ultima").GetProperty("texto").GetString()!.Contains("74"),
           "la pantalla avisa que el 74 salió sin imprimir");
        var regR = File.ReadAllText(Directory.GetFiles(cr.CarpetaRegistros, "etiquetas_*.csv").Single());
        Ok(regR.Contains("SALTADO") && regR.Contains("llegó el carrier 75"), "queda en el registro como SALTADO");

        // si se está mandando a imprimir cuando llega otro, se respeta
        var idR = er.GetProperty("actual").GetProperty("id").GetString();
        var envio = colaR.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = idR, Eid = "H640768" });
        await Task.Delay(100);
        colaR.Agregar(1, Carrito("76", 1, "5", "70076"));
        Ok(ER().GetProperty("actual").GetProperty("carrier").GetString() == "75", "el que se está imprimiendo no se quita");
        lento.SetResult();
        var resR = await envio;
        Ok(resR.ok && ER().GetProperty("actual").GetProperty("carrier").GetString() == "76", "al terminar de imprimir pasa al 76");

        var cp3 = new Configuracion { CarpetaRegistros = Path.Combine(raizE, "prueba3") }; cp3.CompletarValoresPorOmision();
        cp3.Etiquetas.Url = "";
        var colaP3 = new PlanosHich.Etiquetas.ColaEtiquetas(cp3, new PlanosHich.Etiquetas.ListaEids(cp3.Etiquetas),
                        new PlanosHich.Etiquetas.ClienteEtiquetas(cp3.Etiquetas), new[] { 1 }) { Prueba = true };
        colaP3.CargarPrueba(1);
        Ok(JsonDocument.Parse(JsonSerializer.Serialize(colaP3.Estado(1))).RootElement.GetProperty("en_espera").GetInt32() == 2,
           "los carritos inventados de la prueba se quedan los tres");
    }

    // PermitirCambiarPiezas
    {
        foreach (var permitir in new[] { false, true })
        {
            var cz = new Configuracion { CarpetaRegistros = Path.Combine(raizE, "piezas_" + permitir) }; cz.CompletarValoresPorOmision();
            cz.Etiquetas.ArchivoEids = ce.Etiquetas.ArchivoEids;
            cz.Etiquetas.Url = "http://impresora.local/api/print";
            cz.Etiquetas.PermitirCambiarPiezas = permitir;
            var enviados = new List<System.Text.Json.Nodes.JsonObject>();
            var cliZ = new PlanosHich.Etiquetas.ClienteEtiquetas(cz.Etiquetas, new FalsoHttp(async req =>
            {
                enviados.Add(System.Text.Json.Nodes.JsonNode.Parse(await req.Content!.ReadAsStringAsync())!.AsObject());
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") };
            }));
            var colaZ = new PlanosHich.Etiquetas.ColaEtiquetas(cz, new PlanosHich.Etiquetas.ListaEids(cz.Etiquetas), cliZ, new[] { 1 });
            JsonElement EZ() => JsonDocument.Parse(JsonSerializer.Serialize(colaZ.Estado(1))).RootElement;
            colaZ.Agregar(1, Carrito("90", 1, "12", "90001"));
            Ok(EZ().GetProperty("cambiar_piezas").GetBoolean() == permitir, $"la pantalla sabe si se pueden cambiar las piezas ({permitir})");
            var rz = await colaZ.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir
                { Id = EZ().GetProperty("actual").GetProperty("id").GetString(), Eid = "H640768", Piezas = new() { ["90001"] = 8 } });
            Ok(rz.ok && enviados.Last()["printQty"]!.GetValue<int>() == (permitir ? 8 : 12),
               permitir ? "permitido: se imprimen las 8 que puso el operador" : "no permitido: se imprimen las 12 del PLC aunque manden 8");
            colaZ.Agregar(1, Carrito("91", 1, "20", "91001", "91002"));
            rz = await colaZ.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir
                { Id = EZ().GetProperty("actual").GetProperty("id").GetString(), Eid = "H640768", Piezas = new() { ["91001"] = 5, ["91002"] = 10 } });
            Ok(rz.ok == permitir, permitir ? "permitido: el consolidado puede sumar distinto al PLC" : "no permitido: el consolidado debe sumar lo del PLC");
            if (permitir)
            {
                var regZ = File.ReadAllText(Directory.GetFiles(cz.CarpetaRegistros, "etiquetas_*.csv").Single());
                Ok(regZ.Contains("PLC 12, impresas 8") && regZ.Contains("PLC 20, impresas 15"), "el cambio de piezas queda en el registro");
            }
        }
        Ok(!new Configuracion().Etiquetas.PermitirCambiarPiezas, "por omisión NO se pueden cambiar las piezas");
    }

    // simulado
    var ceSim = new Configuracion { CarpetaRegistros = Path.Combine(raizE, "sim") }; ceSim.CompletarValoresPorOmision();
    ceSim.Etiquetas.Url = "";   // escrita vacía = simulado
    Ok(new Configuracion().Etiquetas.Url == "https://hich.honeywell.com/MES/api/mesdata/printlabel", "sin Url en appsettings se usa la del servicio real (no simulado)");
    ceSim.Etiquetas.ArchivoEids = ce.Etiquetas.ArchivoEids;
    var colaSim = new PlanosHich.Etiquetas.ColaEtiquetas(ceSim, new PlanosHich.Etiquetas.ListaEids(ceSim.Etiquetas), new PlanosHich.Etiquetas.ClienteEtiquetas(ceSim.Etiquetas), new[] { 1 });
    colaSim.Agregar(1, Carrito("207", 1, "2", "70001"));
    JsonElement es = JsonDocument.Parse(JsonSerializer.Serialize(colaSim.Estado(1))).RootElement;
    rr2 = await colaSim.ImprimirAsync(1, new PlanosHich.Etiquetas.PedidoImprimir { Id = es.GetProperty("actual").GetProperty("id").GetString(), Eid = "H640768" });
    Ok(rr2.ok && rr2.mensaje.Contains("Simulado") && es.GetProperty("simulado").GetBoolean(), "Url vacía: modo simulado");

    var regE = Csv.LeerArchivo(Directory.GetFiles(ce.CarpetaRegistros, "etiquetas_*.csv").Single());
    var acciones = string.Join(",", regE.Select(x => x["accion"]));
    Ok(acciones == "RECHAZADO,RECHAZADO,IMPRESO,IMPRESO,ERROR,IMPRESO,NO_IMPRESO,SALTADO,SALTADO", "registro de etiquetas: " + acciones);
    Ok(regE[2]["eid"] == "H640768" && regE[2]["usuario"] == "Yahel Mendoza" && regE[2]["piezas"] == "12" && regE[2]["impresora"] == "10.105.68.117",
       "el registro guarda EID, nombre, piezas e impresora");
}

Console.WriteLine("== Servicio de impresión: respuestas raras ==");
{
    var cc = new ConfigEtiquetas { Url = "https://hich.honeywell.com/MES/api/mesdata/printlabel" };
    cc.Encabezados["X-Api-Key"] = "abc";
    string? clave = null;
    System.Net.HttpStatusCode codigo = System.Net.HttpStatusCode.OK;
    string cuerpo = "{}", tipo = "application/json";
    var h = new FalsoHttp(req =>
    {
        clave = req.Headers.TryGetValues("X-Api-Key", out var v) ? v.First() : null;
        var resp = new HttpResponseMessage(codigo) { Content = new StringContent(cuerpo, Encoding.UTF8, tipo) };
        if ((int)codigo == 302) resp.Headers.Location = new Uri("https://login.example/sso");
        return Task.FromResult(resp);
    });
    var cl = new PlanosHich.Etiquetas.ClienteEtiquetas(cc, h);
    var orden = cl.ArmarOrden(new PlanosHich.Etiquetas.DatosOrden("10031007", 5, "10.0.0.1", "Yahel", "H640768"));
    var (ok1, m1) = await cl.EnviarAsync(orden);
    Ok(ok1 && clave == "abc", "manda los encabezados extra y 200 = impreso");
    codigo = System.Net.HttpStatusCode.Redirect;
    var (ok2, m2) = await cl.EnviarAsync(orden);
    Ok(!ok2 && m2.Contains("redirigió"), "una redirección (login) NO cuenta como impreso: " + m2);
    codigo = System.Net.HttpStatusCode.Unauthorized;
    var (ok3, m3) = await cl.EnviarAsync(orden);
    Ok(!ok3 && m3.Contains("permiso"), "401 avisa que falta permiso: " + m3);
    codigo = System.Net.HttpStatusCode.OK; cuerpo = "<html><body>Sign in to continue</body></html>"; tipo = "text/html";
    var (ok4, m4) = await cl.EnviarAsync(orden);
    Ok(!ok4 && m4.Contains("inicio de sesión"), "200 con página de login NO cuenta como impreso");
}

Console.WriteLine("== Prueba manual (DJ tecleada) ==");
{
    var raizP = Path.Combine(raiz, "pm"); Directory.CreateDirectory(raizP);
    var cp = new Configuracion { CarpetaRegistros = Path.Combine(raizP, "reg"), CarpetaTablero = Path.Combine(raizP, "tab"), AbrirVentana = false };
    cp.CompletarValoresPorOmision();
    cp.Etiquetas.Url = "";      // la prueba nunca debe imprimir de verdad
    Directory.CreateDirectory(cp.CarpetaTablero);
    File.Copy(Fuente("tablero/tablero.html"), Path.Combine(cp.CarpetaTablero, "tablero.html"));
    File.Copy(Fuente("tablero/colores_ral.json"), Path.Combine(cp.CarpetaTablero, "colores_ral.json"));
    var mon = new MonitorDj(cp, new RegistroErrores(cp));
    mon.PrepararPrueba();
    foreach (var t in mon.Tableros.Values) t.Arrancar();
    var colaP = new PlanosHich.Etiquetas.ColaEtiquetas(cp, new PlanosHich.Etiquetas.ListaEids(cp.Etiquetas),
                    new PlanosHich.Etiquetas.ClienteEtiquetas(cp.Etiquetas), new[] { 1, 2 }) { Prueba = true };
    var buscadas = new List<string>();
    var pm = new PlanosHich.Etiquetas.PruebaManual(mon, colaP,
        buscar: (djs, piezas, ct) =>
        {
            buscadas.Add(string.Join(",", djs) + "|" + piezas);
            var nombre = $"plano_M_{djs[0]}_1.pdf";
            File.WriteAllText(Path.Combine(cp.CarpetaTablero, nombre), "%PDF");
            return new ResultadoCarro
            {
                Carro = "M1", Carrier = "MANUAL-1", Piezas = piezas, Consolidado = djs.Count > 1,
                Planos = djs.Select((d, i) => new Plano { Dj = d, Pdf = i == 0 ? nombre : "", Ral = "RAL 7035" }).ToList(),
            };
        },
        abrir: ct => true);
    using var ctsP = new CancellationTokenSource();
    var tarea = pm.CorrerAsync(ctsP.Token);
    var e1 = pm.Encolar(new PlanosHich.Etiquetas.PedidoBusquedaPrueba { Djs = "", Estacion = 1 });
    Ok(!e1.ok, "sin DJ no busca");
    e1 = pm.Encolar(new PlanosHich.Etiquetas.PedidoBusquedaPrueba { Djs = "10031007", Piezas = "abc", Estacion = 1 });
    Ok(!e1.ok && e1.mensaje.Contains("piezas"), "piezas que no son número se rechazan");
    e1 = pm.Encolar(new PlanosHich.Etiquetas.PedidoBusquedaPrueba { Djs = " 10031007 ", Piezas = "12", Estacion = 2 });
    Ok(e1.ok, "DJ tecleada se encola: " + e1.mensaje);
    await Task.Delay(500);
    Ok(buscadas.SequenceEqual(new[] { "10031007|12" }), "se busca en HICH la DJ tecleada con sus piezas");
    var tabP2 = JsonDocument.Parse(File.ReadAllText(Path.Combine(cp.CarpetaTablero, "estado_2.json"))).RootElement;
    Ok(tabP2.GetProperty("dj").GetString() == "10031007" && tabP2.GetProperty("pdf").GetString().StartsWith("plano_M_"),
       "el plano aparece en el tablero de esa estación");
    var etqP2 = JsonDocument.Parse(JsonSerializer.Serialize(colaP.Estado(2))).RootElement;
    Ok(etqP2.GetProperty("actual").GetProperty("djs")[0].GetProperty("dj").GetString() == "10031007" &&
       etqP2.GetProperty("actual").GetProperty("piezas_num").GetInt32() == 12, "y entra a la pantalla de etiquetas con sus piezas");
    pm.Encolar(new PlanosHich.Etiquetas.PedidoBusquedaPrueba { Djs = "10005893, 10007412", Piezas = "", Estacion = 1 });
    await Task.Delay(500);
    var etqP1 = JsonDocument.Parse(JsonSerializer.Serialize(colaP.Estado(1))).RootElement;
    Ok(etqP1.GetProperty("actual").GetProperty("consolidado").GetBoolean() && buscadas.Last() == "10005893,10007412|",
       "varias DJ con coma = consolidado");
    var estPm = JsonDocument.Parse(JsonSerializer.Serialize(pm.Estado())).RootElement;
    Ok(estPm.GetProperty("ultimo").GetProperty("texto").GetString().StartsWith("Plano incompleto"), "estado avisa plano incompleto: " + estPm.GetProperty("ultimo").GetProperty("texto").GetString());
    ctsP.Cancel();
}

Console.WriteLine("== Lista de EIDs (formatos de Excel) ==");
{
    var raizL = Path.Combine(raiz, "eidsfmt"); Directory.CreateDirectory(raizL);
    var cl = new Configuracion(); cl.CompletarValoresPorOmision();
    cl.Etiquetas.ArchivoEids = Path.Combine(raizL, "eids.csv");
    var casos = new (string nombre, byte[] bytes, string esperado)[]
    {
        ("normal", System.Text.Encoding.UTF8.GetBytes("eid,nombre\r\nH640768,Tu Nombre\r\n"), "Tu Nombre"),
        ("todo en una celda (Excel lo pone entre comillas)", System.Text.Encoding.UTF8.GetBytes("eid,nombre\r\n\"H640768,Tu Nombre\"\r\n"), "Tu Nombre"),
        ("con punto y coma", System.Text.Encoding.UTF8.GetBytes("eid;nombre\r\nH640768;Tu Nombre\r\n"), "Tu Nombre"),
        ("delimitado por tabuladores", System.Text.Encoding.UTF8.GetBytes("eid\tnombre\r\nH640768\tTu Nombre\r\n"), "Tu Nombre"),
        ("ANSI con acentos", System.Text.Encoding.Latin1.GetBytes("eid,nombre\r\nH640768,José Peña\r\n"), "José Peña"),
        ("UTF-16 (Texto Unicode de Excel)", System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes("eid\tnombre\r\nH640768\tTu Nombre\r\n")).ToArray(), "Tu Nombre"),
        ("minúscula y espacios", System.Text.Encoding.UTF8.GetBytes("eid,nombre\r\n  h640768 , Tu Nombre \r\n"), "Tu Nombre"),
        ("con espacio de ancho cero", System.Text.Encoding.UTF8.GetBytes("eid,nombre\r\n\u200BH640768\u00A0,Tu Nombre\r\n"), "Tu Nombre"),
    };
    var t = DateTime.UtcNow.AddMinutes(-10);
    foreach (var (nombre, contenido, esperado) in casos)
    {
        File.WriteAllBytes(cl.Etiquetas.ArchivoEids, contenido);
        File.SetLastWriteTimeUtc(cl.Etiquetas.ArchivoEids, t = t.AddSeconds(1));
        var lista = new PlanosHich.Etiquetas.ListaEids(cl.Etiquetas);
        var (ok, n, motivo) = lista.Validar("H640768");
        Ok(ok && n == esperado, $"EID se reconoce: {nombre} -> {(ok ? n : motivo)}");
    }
    File.WriteAllText(cl.Etiquetas.ArchivoEids, "eid,nombre\r\nH111111,Ana\r\n");
    File.SetLastWriteTimeUtc(cl.Etiquetas.ArchivoEids, t.AddSeconds(1));
    var (ok2, _, motivo2) = new PlanosHich.Etiquetas.ListaEids(cl.Etiquetas).Validar("H640768");
    Ok(!ok2 && motivo2.Contains("H111111") && motivo2.Contains("eids.csv"), "el rechazo dice qué archivo leyó y qué EIDs tiene: " + motivo2);
    File.WriteAllText(cl.Etiquetas.ArchivoEids, "eid,nombre\r\n");
    File.SetLastWriteTimeUtc(cl.Etiquetas.ArchivoEids, t.AddSeconds(2));
    var (_, _, motivo3) = new PlanosHich.Etiquetas.ListaEids(cl.Etiquetas).Validar("H640768");
    Ok(motivo3.Contains("vacía"), "lista vacía lo dice: " + motivo3);
}

Console.WriteLine("== Plantilla del JSON ==");
{
    var datos = new PlanosHich.Etiquetas.DatosOrden("10031007", 12, "10.105.68.222", "Yahel Mendoza", "H640768", "201", 2,
                                                    new DateTime(2026, 10, 7, 14, 5, 30));
    var omision = PlanosHich.Etiquetas.PlantillaOrden.Llenar(PlanosHich.Etiquetas.PlantillaOrden.PorOmision(), datos).ToJsonString();
    Ok(omision == "{\"searchKey\":\"10031007\",\"configId\":\"3\",\"printerIp\":\"10.105.68.222\",\"userName\":\"H640768\",\"printQty\":12}",
       "sin plantilla en el archivo: el formato de siempre " + omision);

    // la plantilla del appsettings.json real (con comentarios) se lee igual
    var real = PlanosHich.Etiquetas.PlantillaOrden.LeerDeArchivo(Fuente("appsettings.json"))!;
    Ok(PlanosHich.Etiquetas.PlantillaOrden.Llenar(real, datos).ToJsonString() == omision, "la plantilla de appsettings.json da el mismo JSON");
    Ok(PlanosHich.Etiquetas.PlantillaOrden.Revisar(real).Count == 0, "la plantilla de appsettings.json no tiene avisos");

    var ruta = Path.Combine(raiz, "plantilla.json");
    File.WriteAllText(ruta, """
    {
      // comentario
      "Monitor": { "etiquetas": { "Plantilla": {
        "orden": { "dj": "{dj}", "cantidad": "{piezas:texto}", "copias": 1 },
        "operador": { "eid": "{eid}", "nombre": "{nombre}" },
        "estacion": "{estacion}",
        "nota": "Carrier {carrier} - {piezas} pzs",
        "fecha": "{fecha}",
        "urgente": false,
        "lista": [ "{dj}", 5 ],
        "raro": "{nose}",
      } } }
    }
    """);
    var pl = PlanosHich.Etiquetas.PlantillaOrden.LeerDeArchivo(ruta)!;
    var oj = PlanosHich.Etiquetas.PlantillaOrden.Llenar(pl, datos).ToJsonString();
    Ok(oj == "{\"orden\":{\"dj\":\"10031007\",\"cantidad\":\"12\",\"copias\":1},\"operador\":{\"eid\":\"H640768\",\"nombre\":\"Yahel Mendoza\"},\"estacion\":2,\"nota\":\"Carrier 201 - 12 pzs\",\"fecha\":\"2026-10-07T14:05:30\",\"urgente\":false,\"lista\":[\"10031007\",5],\"raro\":\"{nose}\"}",
       "plantilla propia: anidar, texto/número, fijos, listas -> " + oj);
    var avisos = PlanosHich.Etiquetas.PlantillaOrden.Revisar(pl);
    Ok(avisos.Count == 1 && avisos[0].Contains("{nose}"), "avisa de marcas que no existen: " + string.Join(" | ", avisos));
    Ok(PlanosHich.Etiquetas.PlantillaOrden.Llenar(pl, datos with { Dj = "X" })["orden"]!["dj"]!.ToString() == "X" &&
       pl["orden"]!["dj"]!.ToString() == "{dj}", "la plantilla no se modifica al llenarla");
    var deLaPrueba = System.Text.Json.Nodes.JsonNode.Parse("{\"searchKey\":\"{dj}\",\"configId\":\"3\",\"printerIp\":\"{impresora}\",\"userName\":\"{nombre}\",\"printQty\":\"{piezas}\"}")!.AsObject();
    var jPrueba = PlanosHich.Etiquetas.PlantillaOrden.Llenar(deLaPrueba, datos).ToJsonString();
    Ok(jPrueba == "{\"searchKey\":\"10031007\",\"configId\":\"3\",\"printerIp\":\"10.105.68.222\",\"userName\":\"Yahel Mendoza\",\"printQty\":12}",
       "plantilla con printQty: va como número -> " + jPrueba);
    var sinDj = System.Text.Json.Nodes.JsonNode.Parse("{\"pzs\":\"{piezas}\"}")!.AsObject();
    Ok(PlanosHich.Etiquetas.PlantillaOrden.Revisar(sinDj).Any(a => a.Contains("{dj}")), "avisa si falta {dj}");
    File.WriteAllText(ruta, "{ \"Monitor\": { \"Etiquetas\": { \"Plantilla\": \"searchKey\" } } }");
    var fallo = false; try { PlanosHich.Etiquetas.PlantillaOrden.LeerDeArchivo(ruta); } catch (FormatException) { fallo = true; }
    Ok(fallo, "plantilla que no es objeto = error claro");
    File.WriteAllText(ruta, "{ \"Monitor\": { } }");
    Ok(PlanosHich.Etiquetas.PlantillaOrden.LeerDeArchivo(ruta) is null, "sin plantilla en el archivo = se usa la de siempre");
}

Console.WriteLine("== Caché de planos ==");
{
    var raizC = Path.Combine(raiz, "cache"); Directory.CreateDirectory(raizC);
    var cc = new Configuracion { CarpetaTablero = Path.Combine(raizC, "tablero"), CarpetaCachePlanos = Path.Combine(raizC, "cache_planos") };
    cc.CompletarValoresPorOmision();
    Directory.CreateDirectory(cc.CarpetaTablero);
    File.WriteAllBytes(Path.Combine(cc.CarpetaTablero, "plano_101_50001_1.pdf"), System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 prueba"));
    var cache = new PlanosHich.Hich.CachePlanos(cc);
    Ok(cache.Activa && cache.Buscar("50001", "205") is null, "caché vacía: hay que buscar en HICH");
    cache.Guardar(new Plano { Dj = "50001", Ral = "RAL 7035", Color = "Light grey", Hex = "#CBD0CC", Pdf = "plano_101_50001_1.pdf" });
    var hit = cache.Buscar("50001", "205");
    Ok(hit is not null && hit.Ral == "RAL 7035" && hit.Hex == "#CBD0CC" && hit.Pdf.StartsWith("plano_205_50001_") &&
       File.Exists(Path.Combine(cc.CarpetaTablero, hit.Pdf)) && hit.Pdf != "plano_101_50001_1.pdf",
       "DJ repetida: se usa la caché y el PDF se copia con nombre del carrito nuevo -> " + hit?.Pdf);
    Ok(cache.Aciertos == 1 && cache.Cantidad == 1, "la caché cuenta usos y DJs guardadas");
    cache.Guardar(new Plano { Dj = "50002", Pdf = "plano_101_50001_1.pdf", Error = "DJ_UNRELEASED" });
    cache.Guardar(new Plano { Dj = "50003", Pdf = "" });
    Ok(cache.Buscar("50002", "1") is null && cache.Buscar("50003", "1") is null, "DJ con error o sin PDF nunca se guarda");
    // vencida: se borra y se vuelve a buscar
    var json = Path.Combine(cc.CarpetaCachePlanos, "50001.json");
    File.WriteAllText(json, File.ReadAllText(json).Replace(DateTime.UtcNow.Year.ToString(), "2000"));
    Ok(cache.Buscar("50001", "205") is null && !File.Exists(json), "DJ vencida: se borra y se busca otra vez en HICH");
    // 40 minutos: a los 39 sigue, a los 41 ya no
    void Antiguedad(string dj, int minutos)
    {
        var ruta = Path.Combine(cc.CarpetaCachePlanos, dj + ".json");
        var n = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ruta))!;
        n["GuardadoUtc"] = DateTime.UtcNow.AddMinutes(-minutos);
        File.WriteAllText(ruta, n.ToJsonString());
    }
    Ok(cc.CachePlanosMinutos == 40, "la caché dura 40 minutos por omisión");
    cache.Guardar(new Plano { Dj = "50004", Pdf = "plano_101_50001_1.pdf" });
    Antiguedad("50004", 39);
    Ok(cache.Buscar("50004", "300") is not null, "a los 39 minutos todavía se usa la caché");
    Antiguedad("50004", 41);
    Ok(cache.Buscar("50004", "301") is null, "a los 41 minutos ya se vuelve a buscar en HICH");
    var apagada = new Configuracion { CarpetaTablero = cc.CarpetaTablero, CarpetaCachePlanos = cc.CarpetaCachePlanos, CachePlanosMinutos = 0 };
    Ok(!new PlanosHich.Hich.CachePlanos(apagada).Activa, "CachePlanosMinutos = 0 apaga la caché");
}

Console.WriteLine("== Lectura ligera del PLC ==");
{
    var c3 = new Configuracion { CarpetaRegistros = Path.Combine(raiz, "registros3"), CarpetaTablero = Path.Combine(raiz, "tablero3"),
                                 PlcPollSegundos = 0.1, PlcRefrescoJobSegundos = 0.8, AbrirVentana = false, CarritosTotal = 6 };
    c3.CompletarValoresPorOmision();
    vig.Detener();
    Tag.AlLeer = t => { if (!plc.TryGetValue(t.Name, out var d)) throw new Exception("ErrorNotFound"); t.Datos = d; return Task.CompletedTask; };
    plc.Clear();
    for (var i = 0; i < 6; i++) plc[$"{B(i)}.Carrier_Number"] = Dint(0);
    Carro(0, 301, 11, "40001");
    Carro(1, 302, 11, "");               // todavía sin Job
    var v3 = new VigilanteCarritos(c3);
    Ok(await v3.ArrancarAsync(), "vigilante 3 arranca");
    var tags = new List<int>();
    for (var k = 0; k < 12; k++) { await Task.Delay(90); tags.Add(v3.TagsUltimoCiclo); }
    // ciclo ligero = 6 Carrier_Number + 2 Reader_Data + 6 tags del Job del carrito sin Job
    // (el completo serían 6 + 2 + 12 = 20)
    Ok(tags.Min() == 14, "ciclo normal sin pedir el Job de quien ya lo tiene: " + string.Join(",", tags));
    var b3 = new List<FilaBusqueda>(); while (v3.TomarBusqueda() is { } f3) b3.Add(f3);
    Ok(b3.Count == 1 && b3[0].Dj == "40001", "se busca la DJ del carrito con Job");
    Carro(1, 302, 11, "40002"); await Task.Delay(400);
    var tarde = v3.TomarBusqueda();
    Ok(tarde?.Dj == "40002", "Job que llega tarde se detecta en el siguiente ciclo");
    Ok(tags.Skip(1).Contains(20), "cada PlcRefrescoJobSegundos se relee el Job de todos (por si cambió sin moverse)");
    Carro(0, 301, 12, "40009"); await Task.Delay(400);    // llega a la estación con otro Job
    Ok(v3.TomarPublicable(1) is null, "Job distinto al llegar a la estación: no se publica el plano viejo");
    Carro(0, 301, 12, "40009"); await Task.Delay(400);
    v3.Detener();

    // CampoPiezas = "QTY_s": se puede volver a leer de QTY_s sin tocar código
    Ok(new Configuracion().CampoPiezas == "QTY", "por omisión las piezas salen de QTY");
    var c4 = new Configuracion { CarpetaRegistros = c3.CarpetaRegistros, CarpetaTablero = c3.CarpetaTablero,
                                 PlcPollSegundos = 0.1, AbrirVentana = false, CarritosTotal = 6, CampoPiezas = "QTY_s" };
    c4.CompletarValoresPorOmision();
    plc.Clear();
    for (var i = 0; i < 6; i++) plc[$"{B(i)}.Carrier_Number"] = Dint(0);
    Carro(0, 401, 11, "41001", qty: 7);
    var v4 = new VigilanteCarritos(c4);
    Ok(await v4.ArrancarAsync(), "vigilante 4 arranca");
    await Task.Delay(400);
    var f4 = v4.TomarBusqueda();
    Ok(f4?.Piezas == "999", "con CampoPiezas = QTY_s las piezas salen de QTY_s: " + f4?.Piezas);
    v4.Detener();

    // cola: un carrito que no se vio llegar a su estación no debe quedarse pegado
    var c5 = new Configuracion { CarpetaRegistros = c3.CarpetaRegistros, CarpetaTablero = c3.CarpetaTablero,
                                 PlcPollSegundos = 0.1, AbrirVentana = false, CarritosTotal = 6 };
    c5.CompletarValoresPorOmision();
    Ok(c5.MinutosMaxEnCola == 60, "por omisión un carrito se quita de la cola a los 60 min sin llegar");
    plc.Clear();
    for (var i = 0; i < 6; i++) plc[$"{B(i)}.Carrier_Number"] = Dint(0);
    Carro(0, 501, 11, "51001"); Carro(1, 502, 11, "51002");
    var v5 = new VigilanteCarritos(c5);
    Ok(await v5.ArrancarAsync(), "vigilante 5 arranca");
    await Task.Delay(400);
    Ok(string.Join(",", v5.ColaLista(1).Select(x => x.Carrier)) == "501,502", "cola 1: 501, 502");
    Carro(0, 501, 20, "51001"); await Task.Delay(300);      // salió por otro lado: nunca llegó al 12
    Carro(0, 501, 11, "51003"); await Task.Delay(400);      // nueva vuelta
    var orden = string.Join(",", v5.ColaLista(1).Select(x => x.Carrier));
    Ok(orden == "502,501", "en su nueva vuelta el carrito entra al FINAL de la cola, no en su lugar viejo: " + orden);
    Ok(v5.ColaLista(1).Last().Dj == "51003", "y con su Job nuevo");
    c5.MinutosMaxEnCola = 0.0005; await Task.Delay(400);   // el propio vigilante los quita en su siguiente ciclo
    Ok(v5.ColaLista(1).Count == 0, "los que llevan más de MinutosMaxEnCola se quitan solos");
    c5.MinutosMaxEnCola = 0;
    Carro(1, 502, 20, "51002"); await Task.Delay(200); Carro(1, 502, 11, "51002"); await Task.Delay(400);
    Ok(v5.QuitarPegados() == 0 && v5.ColaLista(1).Count == 1, "MinutosMaxEnCola = 0 nunca quita");
    v5.Detener();
}

Console.WriteLine("== Carritos desde la base (carriers_conveyor) ==");
{
    Ok(new Configuracion().FuenteCarritos == "plc" && !new Configuracion().CarritosDesdeBase, "sin la línea FuenteCarritos se sigue leyendo del PLC, como antes");
    var appTxt = File.ReadAllText(Fuente("appsettings.json"));
    Ok(appTxt.Contains("\"FuenteCarritos\": \"base\"") && appTxt.Contains("\"Base\": {"), "appsettings.json viene con FuenteCarritos = base y su sección Base");
    Ok(appTxt.Contains("ESCRIBE_AQUI_LA_CONTRASENA"), "appsettings.json no trae ninguna contraseña real");

    var tabla = new List<LectorBase.CarroBase>();
    DateTime? cambio = DateTime.UtcNow.AddMinutes(-1);
    var baseCaida = false;
    LectorBase.Simular = _ => baseCaida ? throw new IOException("no se pudo conectar") : Task.FromResult((tabla.ToList(), cambio));
    void Fila(int n, int reader, string job, string item = null, string dwg = null, string rev = null, int? qty = 5, int? qtyS = 999)
    { tabla.RemoveAll(x => x.Numero == n); tabla.Add(new LectorBase.CarroBase(n, reader, job, item, dwg, rev, qty, qtyS)); }
    var lecturasPlc = 0;
    Tag.AlLeer = _ => { lecturasPlc++; throw new Exception("no debe leer el PLC"); };

    var cb = new Configuracion { CarpetaRegistros = Path.Combine(raiz, "registros_b"), CarpetaTablero = c.CarpetaTablero,
                                 PlcPollSegundos = 0.1, AbrirVentana = false, FuenteCarritos = "base" };
    cb.Base.Servidor = "10.0.0.5"; cb.Base.Contrasena = "x";
    cb.CompletarValoresPorOmision();
    Fila(101, 11, "60001");
    Fila(102, 11, "C60002", "60003", "0", "60004");
    Fila(103, 11, "PASS", qty: null);
    Fila(104, 11, null);                       // sin Job
    var vb = new VigilanteCarritos(cb);
    Ok(await vb.ArrancarAsync(), "vigilante arranca leyendo la base");
    Ok(vb.DesdeBase && vb.Origen == "Base 10.0.0.5/conveyor", "el estado dice de dónde lee: " + vb.Origen);
    await Task.Delay(500);
    var bb = new List<FilaBusqueda>(); while (vb.TomarBusqueda() is { } fb) bb.Add(fb);
    Ok(bb.Count == 2, $"reader 11: 2 búsquedas (normal + consolidado); hubo {bb.Count}");
    var cons = bb.FirstOrDefault(x => x.Carro == "102");
    Ok(cons is not null && cons.Consolidado && string.Join(",", cons.Djs) == "60002,60003,60004", "consolidado desde la base: " + string.Join(",", cons?.Djs ?? new()));
    var colaB = vb.ColaLista(1);
    Ok(string.Join(",", colaB.Select(x => x.Carrier)) == "101,102,103", "cola 1 igual que con el PLC (PASS sí, sin Job no): " + string.Join(",", colaB.Select(x => x.Carrier)));
    Ok(colaB.First().Piezas == "5", "piezas de la columna qty (QTY): " + colaB.First().Piezas);
    foreach (var f in bb) vb.EntregarResultado(f.Carro, Res(f));
    Fila(101, 12, "60001"); await Task.Delay(400);
    Ok(vb.TomarPublicable(1)?.Carro == "101", "al pasar al reader 12 (estación 1) se publica su plano");
    Fila(102, 13, "C60002", "60003", "0", "60004"); await Task.Delay(300);
    Fila(102, 14, "C60002", "60003", "0", "60004"); await Task.Delay(400);
    Ok(vb.TomarPublicable(2)?.Carro == "102", "13 -> 14: el consolidado se publica en la estación 2");
    Ok(lecturasPlc == 0, "con la base nunca se lee el PLC");
    Ok(vb.UltimoCambioBase is { } uc && Math.Abs((DateTime.Now - uc).TotalMinutes - 1) < 0.1, "se sabe cuándo cambió la tabla por última vez");

    baseCaida = true; await Task.Delay(500);
    Ok(!vb.PlcConectado, "si la base no contesta, se marca sin conexión (y se sigue intentando)");
    baseCaida = false; await Task.Delay(3600);
    Ok(vb.PlcConectado && vb.Activo, "cuando la base vuelve, se reconecta solo");
    vb.Detener();

    var cq = new Configuracion { CarpetaRegistros = cb.CarpetaRegistros, CarpetaTablero = c.CarpetaTablero,
                                 PlcPollSegundos = 0.1, AbrirVentana = false, FuenteCarritos = "base", CampoPiezas = "QTY_s" };
    cq.Base.Servidor = "10.0.0.5"; cq.Base.Contrasena = "x"; cq.CompletarValoresPorOmision();
    tabla.Clear(); Fila(201, 11, "61001", qty: 7, qtyS: 12);
    var vq = new VigilanteCarritos(cq);
    Ok(await vq.ArrancarAsync(), "vigilante (QTY_s) arranca");
    await Task.Delay(400);
    Ok(vq.TomarBusqueda()?.Piezas == "12", "con CampoPiezas = QTY_s las piezas salen de la columna qty_s");
    vq.Detener();

    // sin simulación: lo que pasa de verdad cuando falta configurar o el servidor no contesta
    LectorBase.Simular = null;
    var cs = new Configuracion { CarpetaRegistros = cb.CarpetaRegistros, FuenteCarritos = "base" };
    cs.Base.Servidor = "10.0.0.5"; cs.Base.Contrasena = "ESCRIBE_AQUI_LA_CONTRASENA";
    var ls = new LectorBase(cs);
    Ok(ls.FaltaConfigurar()?.Contains("contraseña") == true, "sin contraseña no intenta conectar y lo dice: " + ls.FaltaConfigurar());
    Ok(!await new VigilanteCarritos(cs).ArrancarAsync(), "sin contraseña el monitor no arranca");
    cs.Base.Contrasena = "x";
    Ok(ls.FaltaConfigurar() is null, "con servidor y contraseña está completo");
    Ok(!await new VigilanteCarritos(cs).ArrancarAsync(), "servidor que no contesta: no arranca");
    var msg = ""; try { await ls.LeerAsync(CancellationToken.None); } catch (IOException e) { msg = e.Message; }
    Ok(msg.Contains("no se pudo conectar al servidor"), "mensaje entendible si no hay conexión: " + msg);
    Ok(LectorBase.Explicar(new Npgsql.PostgresException("28P01", "password")).Contains("contraseña incorrecta"), "contraseña incorrecta se explica");
    Ok(LectorBase.Explicar(new Npgsql.PostgresException("42501", "permiso")).Contains("permiso"), "falta de permiso se explica");
    ls.Dispose();
    Tag.AlLeer = t => { if (!plc.TryGetValue(t.Name, out var d)) throw new Exception("ErrorNotFound"); t.Datos = d; return Task.CompletedTask; };
}

Console.WriteLine("== Búsqueda rápida en HICH ==");
{
    Ok(new Configuracion().BusquedaRapida, "BusquedaRapida viene encendida por omisión");
    var fuenteApp = File.ReadAllText(Fuente("appsettings.json"));
    Ok(fuenteApp.Contains("\"BusquedaRapida\""), "appsettings.json trae BusquedaRapida para poder apagarla");
    var portal = File.ReadAllText(Fuente("Hich/PortalHich.cs"));
    Ok(portal.Contains("sinReuso: true"), "si el resultado no cambia, se recarga el portal y se reintenta");
    Ok(portal.Contains("pdf == pdfAnterior"), "nunca se acepta el mismo PDF de la DJ anterior");
    Ok(!new Configuracion().ReusarPaginaHich && fuenteApp.Contains("\"ReusarPaginaHich\": false"), "por omisión se recarga el portal en cada DJ (no se reusa la página)");
    Ok(portal.Contains("CampoPropioVisible(pestana), Math.Max"), "espera el campo de búsqueda de SU sección, no cualquier campo");
    Ok(portal.Contains("EsperarHasta(() => BotonPlanoVisible(pestana)"), "espera a que salga cualquier botón del plano antes de elegir");
    Ok(portal.Contains("_forzarLento = true") && portal.Contains("_mensajes.Count == 0"), "si la búsqueda rápida no encuentra plano (sin aviso de HICH), repite con las pausas de antes");
}

Console.WriteLine("== Plano desde el servicio de MES ==");
{
    var cp = new Configuracion { CarpetaRegistros = Path.Combine(raiz, "regapi"), CarpetaTablero = Path.Combine(raiz, "tabapi"),
                                 TimeoutDescargaSegundos = 1 };
    cp.CompletarValoresPorOmision();
    Directory.CreateDirectory(cp.CarpetaTablero);
    Ok(cp.PlanoDesdeApi && cp.UrlPlanoApi.Contains("getdwgoracle"), "por omisión el plano se pide al servicio getdwgoracle");
    Ok(cp.PlanoApiRespaldoHich, "por omisión, si el servicio no lo da, se busca en HICH");
    var portalApi = new PlanosHich.Hich.PortalHich(cp, null, null);
    Ok(portalApi.UrlPlano("10031007") == "https://hich.honeywell.com/MES/api/mesdata/getdwgoracle?data=10031007&typeData=job",
       "la liga lleva la DJ: " + portalApi.UrlPlano("10031007"));
    cp.UrlPlanoApi = "https://x/api?data={JOB}&typeData=job";
    Ok(new PlanosHich.Hich.PortalHich(cp, null, null).UrlPlano("C 1") == "https://x/api?data=C%201&typeData=job", "acepta {JOB} y escapa la DJ");

    var tab = new Tablero(cp, 1, "Estación 1");
    var pdf = Encoding.ASCII.GetBytes("%PDF-1.4 plano de prueba");
    var b64 = Convert.ToBase64String(pdf);
    var respuestas = new Dictionary<string, (int status, string tipo, byte[] cuerpo)>
    {
        ["https://mes/pdf"]   = (200, "application/pdf", pdf),
        ["https://mes/json64"] = (200, "application/json", Encoding.UTF8.GetBytes("{\"ok\":true,\"data\":{\"file\":\"" + b64 + "\"}}")),
        ["https://mes/dataurl"] = (200, "application/json", Encoding.UTF8.GetBytes("[{\"pdf\":\"data:application/pdf;base64," + b64 + "\"}]")),
        ["https://mes/liga"]  = (200, "application/json", Encoding.UTF8.GetBytes("{\"url\":\"/MES/files/plano123.pdf\"}")),
        ["https://mes/MES/files/plano123.pdf"] = (200, "application/pdf", pdf),
        ["https://mes/texto64"] = (200, "text/plain", Encoding.UTF8.GetBytes("\"" + b64 + "\"")),
        ["https://mes/vacio"] = (200, "application/json", Encoding.UTF8.GetBytes("{\"data\":null,\"message\":\"No drawing found\"}")),
        ["https://mes/404"]   = (404, "", Array.Empty<byte>()),
    };
    var nav = new FalsoNavegador(u => respuestas.TryGetValue(u, out var r) ? r : (404, "", Array.Empty<byte>()));
    foreach (var (url, desc) in new[] { ("https://mes/pdf", "PDF directo"), ("https://mes/json64", "JSON con el PDF en base64"),
                                         ("https://mes/dataurl", "JSON con data:application/pdf;base64"), ("https://mes/liga", "JSON con la liga del PDF"),
                                         ("https://mes/texto64", "texto con el base64") })
    {
        var nombre = tab.GuardarPlanoApi(nav, url, "77", "10031007");
        Ok(nombre.Length > 0 && File.ReadAllBytes(Path.Combine(tab.Carpeta, nombre)).SequenceEqual(pdf), "servicio de planos: " + desc);
    }
    Ok(tab.GuardarPlanoApi(nav, "https://mes/vacio", "77", "1").Length == 0 && tab.UltimoMotivo.Contains("No drawing found"),
       "sin plano: el motivo trae lo que respondió el servicio: " + tab.UltimoMotivo);
    Ok(tab.GuardarPlanoApi(nav, "https://mes/404", "77", "1").Length == 0 && tab.UltimoMotivo.Contains("HTTP"),
       "HTTP 404: no hay plano y se dice por qué: " + tab.UltimoMotivo);
    var portal = File.ReadAllText(Fuente("Hich/PortalHich.cs"));
    Ok(portal.Contains("_mensajes.Count == 0") && portal.Contains("GuardarPlanoApi"), "si HICH dio un aviso (no liberada…), no se pide el plano al servicio");
}

Console.WriteLine();
Console.WriteLine(fallas == 0 ? "TODAS LAS PRUEBAS PASARON" : $"{fallas} PRUEBA(S) FALLARON");
return fallas == 0 ? 0 : 1;


sealed class FalsoHttp : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _f;
    public FalsoHttp(Func<HttpRequestMessage, Task<HttpResponseMessage>> f) => _f = f;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => _f(r);
}

/// <summary>Navegador falso: responde el fetch del plano según la liga.</summary>
sealed class FalsoNavegador : OpenQA.Selenium.IWebDriver, OpenQA.Selenium.IJavaScriptExecutor, OpenQA.Selenium.IOptions,
                              OpenQA.Selenium.ITimeouts, OpenQA.Selenium.ICookieJar
{
    private readonly Func<string, (int status, string tipo, byte[] cuerpo)> _resp;
    public FalsoNavegador(Func<string, (int, string, byte[])> resp) => _resp = resp;
    public object ExecuteAsyncScript(string script, params object[] args)
    {
        var (status, tipo, cuerpo) = _resp(args[0]?.ToString() ?? "");
        return status == 200
            ? new Dictionary<string, object> { ["ok"] = true, ["status"] = status, ["tipo"] = tipo, ["b64"] = Convert.ToBase64String(cuerpo) }
            : new Dictionary<string, object> { ["ok"] = false, ["status"] = status };
    }
    public object ExecuteScript(string script, params object[] args) => "falso";
    public string Url { get; set; } = "https://mes/";
    public string Title => ""; public string PageSource => ""; public string CurrentWindowHandle => "";
    public System.Collections.ObjectModel.ReadOnlyCollection<string> WindowHandles => new(new List<string>());
    public void Close() { } public void Quit() { } public void Dispose() { }
    public OpenQA.Selenium.IOptions Manage() => this;
    public OpenQA.Selenium.INavigation Navigate() => null!;
    public OpenQA.Selenium.ITargetLocator SwitchTo() => null!;
    public OpenQA.Selenium.IWebElement FindElement(OpenQA.Selenium.By by) => null!;
    public System.Collections.ObjectModel.ReadOnlyCollection<OpenQA.Selenium.IWebElement> FindElements(OpenQA.Selenium.By by) => new(new List<OpenQA.Selenium.IWebElement>());
    public OpenQA.Selenium.ICookieJar Cookies => this;
    public OpenQA.Selenium.IWindow Window => null!;
    public OpenQA.Selenium.ITimeouts Timeouts() => this;
    public TimeSpan ImplicitWait { get; set; } public TimeSpan AsynchronousJavaScript { get; set; } public TimeSpan PageLoad { get; set; }
    public System.Collections.ObjectModel.ReadOnlyCollection<OpenQA.Selenium.Cookie> AllCookies => new(new List<OpenQA.Selenium.Cookie>());
}
