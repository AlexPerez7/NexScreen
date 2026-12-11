namespace NexScreen.Core.Net;

/// <summary>
/// Evita repetir el mismo aviso al usuario: cuando algo falla en cada reconexión de la tablet
/// (cada pocos segundos), Windows encolaría decenas de globos iguales. Lógica pura, con la hora
/// inyectable para los tests. No es seguro entre hilos: se usa desde el hilo de la interfaz.
/// </summary>
internal sealed class NoticeThrottle
{
    private readonly TimeSpan _window;
    private readonly Dictionary<string, DateTime> _lastShown = new();

    public NoticeThrottle(TimeSpan window) => _window = window;

    /// <summary>True si el aviso <paramref name="key"/> se puede mostrar ahora (y lo registra como mostrado).</summary>
    public bool ShouldShow(string key, DateTime now)
    {
        if (_lastShown.TryGetValue(key, out var last) && now - last < _window) return false;
        _lastShown[key] = now;
        return true;
    }
}
