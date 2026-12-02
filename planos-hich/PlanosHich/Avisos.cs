namespace PlanosHich;

/// <summary>
/// Avisa a las pantallas abiertas que algo cambió, para que se actualicen
/// al instante en lugar de esperar su siguiente consulta (Server-Sent
/// Events en /api/avisos). Canales: "tablero-1", "tablero-2", "etiquetas".
/// Si el aviso no llega (red, proxy), las pantallas igual se actualizan
/// solas cada pocos segundos como antes.
/// </summary>
public static class Avisos
{
    public static event Action<string>? Cambio;

    public static void Avisar(string canal)
    {
        try { Cambio?.Invoke(canal); } catch { /* un oyente roto no detiene nada */ }
    }
}
