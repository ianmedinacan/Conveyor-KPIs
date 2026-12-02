namespace PlanosHich;

/// <summary>Preparativos del modo prueba (--prueba-etiquetas).</summary>
public static class Prueba
{
    /// <summary>
    /// La prueba usa sus propias carpetas para no chocar con el monitor real
    /// si los dos corren en la misma PC:
    ///   tablero_prueba\     las páginas, los planos y estado_N.json de la prueba
    ///   perfil_hich_prueba\ la sesión de HICH de la prueba (Edge no deja usar
    ///                       la misma carpeta dos veces)
    /// La primera vez se copian de las del monitor.
    /// </summary>
    public static void PrepararCarpetas(Configuracion c)
    {
        // ---- páginas del tablero ----
        var origen = Configuracion.Ruta(c.CarpetaTablero);
        c.CarpetaTablero = "tablero_prueba";
        var destino = Configuracion.Ruta(c.CarpetaTablero);
        Directory.CreateDirectory(destino);
        if (Directory.Exists(origen))
            foreach (var patron in new[] { "*.html", "colores_*.json" })
                foreach (var f in Directory.GetFiles(origen, patron))
                {
                    try { File.Copy(f, Path.Combine(destino, Path.GetFileName(f)), true); } catch { }
                }

        // ---- sesión de HICH ----
        if (string.IsNullOrWhiteSpace(c.PerfilNavegador)) return;
        var perfilReal = Configuracion.Ruta(c.PerfilNavegador);
        c.PerfilNavegador = c.PerfilNavegador.TrimEnd('/', '\\') + "_prueba";
        var perfilPrueba = Configuracion.Ruta(c.PerfilNavegador);
        if (Directory.Exists(perfilPrueba)) return;

        if (Directory.Exists(perfilReal))
        {
            Log.Info("Primera prueba: copiando la sesión de HICH del monitor...");
            CopiarPerfil(perfilReal, perfilPrueba);
        }
        else
        {
            // sin sesión guardada: Edge a la vista para iniciar sesión una vez
            c.ModoNavegador = "visible";
            Log.Info("No hay sesión de HICH guardada: Edge se abrirá a la vista para que inicies sesión.");
        }
    }

    /// <summary>Copia el perfil de Edge sin cachés ni archivos de bloqueo.</summary>
    private static void CopiarPerfil(string origen, string destino)
    {
        foreach (var dir in Directory.EnumerateDirectories(origen, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(origen, dir);
            if (rel.Contains("Cache", StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.Combine(destino, rel));
        }
        Directory.CreateDirectory(destino);
        foreach (var f in Directory.EnumerateFiles(origen, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(origen, f);
            var nombre = Path.GetFileName(f);
            if (rel.Contains("Cache", StringComparison.OrdinalIgnoreCase) ||
                nombre.StartsWith("Singleton", StringComparison.Ordinal) || nombre == "lockfile")
                continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(destino, rel))!);
                // FileShare.ReadWrite: se puede copiar aunque el monitor tenga Edge abierto
                using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var dst = File.Create(Path.Combine(destino, rel));
                src.CopyTo(dst);
            }
            catch { /* un archivo bloqueado no impide la prueba */ }
        }
    }
}
