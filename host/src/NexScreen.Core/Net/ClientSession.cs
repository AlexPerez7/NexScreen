using System.Diagnostics;
using NexScreen.Core.Audio;
using NexScreen.Core.Display;
using NexScreen.Core.Input;
using NexScreen.Core.Protocol;
using NexScreen.Core.Video;

namespace NexScreen.Core.Net;

/// <summary>Una conexión con un cliente: configuración, monitor virtual, input y keep-alive (el video va en <see cref="VideoStreamer"/>).</summary>
internal sealed class ClientSession
{
    private static readonly TimeSpan ScreenCacheTtl = TimeSpan.FromSeconds(1);
    private const int MaxInputErrorsLogged = 5;

    private readonly HostOptions _options;
    private readonly IStreamObserver _observer;
    private int _inputErrorsLogged;

    public ClientSession(HostOptions options, IStreamObserver observer)
    {
        _options = options;
        _observer = observer;
    }

    /// <summary>Corre la sesión sobre un canal que ya pasó el <see cref="Handshake"/>.</summary>
    public async Task RunAsync(MessageChannel channel, HelloMessage hello, CancellationToken ct)
    {
        var refresh = hello.RefreshRate > 0 ? $" @ {hello.RefreshRate} Hz" : "";
        Log.Info($"Cliente: {hello.Device} {hello.Width}x{hello.Height}{refresh}, {hello.Dpi} dpi");

        // El dispositivo se usa apaisado: el lado largo es el ancho. H.264 necesita lados pares.
        var maxWidth = Math.Max(hello.Width, hello.Height) & ~1;
        var maxHeight = Math.Min(hello.Width, hello.Height) & ~1;
        var fps = StreamTuning.ChooseFps(_options.Fps, hello.RefreshRate);
        var bitrate = _options.ScaleBitrate
            ? StreamTuning.ScaleBitrate(_options.BitrateMbps, maxWidth, maxHeight, fps)
            : _options.BitrateMbps;
        // Solo si el usuario lo activó y la app sabe reproducirlo (las anteriores no lo anuncian en HELLO).
        var audio = _options.Audio && hello.Audio
            ? new AudioConfig("pcm_s16le", WasapiLoopback.SampleRate, WasapiLoopback.Channels)
            : null;
        var (extend, notice) = ResolveExtend();

        // El monitor virtual se agrega antes del CONFIG: si falla, la sesión sigue en espejo y la
        // tablet recibe el aviso en ese mismo mensaje. Cortar la sesión no arregla nada (la tablet
        // se reconectaría y fallaría igual, en bucle).
        Func<CaptureTarget> resolveTarget = () => DxgiOutputs.ByIndex(_options.Monitor);
        if (extend)
        {
            try
            {
                resolveTarget = await AttachVirtualDisplayAsync(maxWidth, maxHeight, fps, hello.Dpi, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"No se pudo extender el escritorio ({ex.Message}); la sesión sigue en espejo");
                DetachVirtualDisplay(rememberPosition: false);
                extend = false;
                // Si el driver no está sano, ResolveExtend ya avisó (y puso un aviso más claro): no repetir.
                if (VirtualDisplayDriver.Check() == DriverState.Working)
                {
                    notice = ExtendFailedNotice;
                    _observer.OnVirtualDisplayFailed(ex.Message);
                }
            }
        }

        await channel.WriteJsonAsync(
            MessageType.Config,
            new ConfigMessage(Wire.Version, "h264", maxWidth, maxHeight, fps, audio, notice),
            ct).ConfigureAwait(false);

        // Recién ahora está todo listo: así un intento que falla no muestra "conectado" cada vez.
        _observer.OnClientConnected(hello.Device, maxWidth, maxHeight);

        try
        {
            await StreamAsync(channel, resolveTarget, new StreamFormat(maxWidth, maxHeight, fps, bitrate), extend, audio is not null, ct)
                .ConfigureAwait(false);
        }
        finally
        {
            if (extend) DetachVirtualDisplay(rememberPosition: true);
        }
    }

    internal const string ExtendFailedNotice =
        "No se pudo extender el escritorio: se está espejando la pantalla principal. Revisa el registro de NexScreen en el PC.";

    /// <summary>Agrega el monitor virtual con la resolución del dispositivo y devuelve cómo resolver su salida de captura.</summary>
    private async Task<Func<CaptureTarget>> AttachVirtualDisplayAsync(int width, int height, int fps, int dpi, CancellationToken ct)
    {
        // Si el monitor virtual quedó en el escritorio (sesión anterior mal cerrada o agregado a mano), partir limpio.
        DetachVirtualDisplay(rememberPosition: false);
        // El monitor virtual toma la resolución y la frecuencia nativas del dispositivo: no hay escalado.
        var gdiName = await VirtualDisplay.AttachAsync(width, height, fps, _options.Position, ct).ConfigureAwait(false);
        // Antes de empezar a capturar: cambiar la escala reconfigura la pantalla.
        var scale = _options.AutoScale ? StreamTuning.AutoScalePercent(dpi) : _options.ScalePercent;
        if (scale is { } percent) ApplyScale(percent);
        // El índice DXGI puede cambiar si el usuario reordena las pantallas durante la sesión.
        return () => VirtualDisplay.CaptureTarget(gdiName);
    }

    /// <summary>
    /// Decide en esta conexión si se extiende el escritorio. Se hace aquí y no al arrancar el host:
    /// el driver puede aparecer o caerse mientras el host sigue abierto. Devuelve además el aviso que
    /// hay que mostrarle al usuario en el dispositivo (null si no hace falta).
    /// </summary>
    private (bool Extend, string? Notice) ResolveExtend()
    {
        var driver = VirtualDisplayDriver.Check();
        var mode = _options.ResolveMode(driver == DriverState.Working);
        if (driver != DriverState.Working && _options.Mode != ScreenMode.Mirror)
        {
            Log.Warn(driver == DriverState.Broken ? HostStartup.BrokenDriverMessage : HostStartup.NotInstalledDriverMessage);
            _observer.OnVirtualDisplayUnavailable(driver);
        }

        if (mode == ScreenMode.Mirror) Log.Info($"Modo espejo: se captura el monitor {_options.Monitor}");
        return (mode == ScreenMode.Extend, MirrorNotice(driver, _options.Mode));
    }

    /// <summary>
    /// Aviso para el dispositivo cuando sale en espejo sin que el usuario lo haya pedido, o null.
    /// </summary>
    internal static string? MirrorNotice(DriverState driver, ScreenMode requested) => (driver, requested) switch
    {
        (DriverState.Working, _) => null,
        (_, ScreenMode.Mirror) => null,
        (DriverState.Broken, _) =>
            "El monitor virtual no está funcionando: se está espejando la pantalla principal. Repáralo desde el menú de NexScreen en el PC.",
        _ => "El monitor virtual no está instalado: se está espejando la pantalla principal.",
    };

    private static void ApplyScale(int percent)
    {
        try
        {
            var applied = DisplayConfig.SetVirtualScale(percent);
            // Windows limita la escala según la resolución (por ejemplo, 225 % en 3120×1440).
            Log.Info(applied == percent
                ? $"Escala del dispositivo: {applied} %"
                : $"Escala del dispositivo: {applied} % (se pidió {percent} %; es lo más cercano que permite Windows)");
        }
        catch (InvalidOperationException ex)
        {
            // Sin escala el dispositivo funciona igual (texto más chico): no cortar la sesión.
            Log.Warn($"No se pudo ajustar la escala del dispositivo: {ex.Message}");
        }
    }

    private static void DetachVirtualDisplay(bool rememberPosition)
    {
        try
        {
            VirtualDisplay.Detach(rememberPosition);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Warn($"No se pudo quitar el monitor virtual: {ex.Message}");
        }
    }

    private async Task StreamAsync(MessageChannel channel, Func<CaptureTarget> resolveTarget, StreamFormat format, bool extended, bool audio, CancellationToken ct)
    {
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var injector = new PointerInjector(CachedScreen(resolveTarget));
        var streamer = new VideoStreamer(_options, _observer, channel, resolveTarget, format, extended);
        var receive = ReceiveLoopAsync(channel, injector, streamer, sessionCts.Token);
        var video = streamer.RunAsync(sessionCts.Token);
        // El audio es accesorio: si falla no corta la sesión (AudioStreamer registra el error y termina).
        var audioTask = audio ? new AudioStreamer(channel).RunAsync(sessionCts.Token) : Task.CompletedTask;

        var finished = await Task.WhenAny(receive, video).ConfigureAwait(false);
        await sessionCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(receive, video, audioTask).ConfigureAwait(false);
        }
        catch
        {
            // La otra tarea falla al cancelarse o al cerrarse el socket; lo relevante es la primera.
        }

        await finished.ConfigureAwait(false);
    }

    /// <summary>
    /// Rectángulo del monitor capturado para mapear el input. Se cachea un momento porque llegan
    /// cientos de eventos por segundo, y se refresca por si el usuario mueve el monitor.
    /// </summary>
    private static Func<ScreenRect> CachedScreen(Func<CaptureTarget> resolveTarget)
    {
        ScreenRect? cached = null;
        var age = Stopwatch.StartNew();
        return () =>
        {
            if (cached is null || age.Elapsed > ScreenCacheTtl)
            {
                cached = DxgiOutputs.Bounds(resolveTarget());
                age.Restart();
            }

            return cached.Value;
        };
    }

    private async Task ReceiveLoopAsync(
        MessageChannel channel, PointerInjector injector, VideoStreamer streamer, CancellationToken ct)
    {
        while (await channel.ReadAsync(ct).ConfigureAwait(false) is { } message)
        {
            switch (message.Type)
            {
                case MessageType.Ping:
                    await channel.WriteAsync(MessageType.Pong, message.Payload, ct).ConfigureAwait(false);
                    break;
                case MessageType.Pointer:
                    InjectPointer(injector, message.Payload);
                    break;
                case MessageType.RequestKeyframe:
                    streamer.RequestKeyframe();
                    break;
                case MessageType.Pong:
                    break;
                default:
                    Log.Debug($"Mensaje ignorado: {message.Type}");
                    break;
            }
        }

        Log.Info("El cliente cerró la conexión");
    }

    /// <summary>Un error de input no debe cortar el video: se registra (con límite) y se sigue.</summary>
    private void InjectPointer(PointerInjector injector, byte[] payload)
    {
        try
        {
            injector.Inject(PointerMessage.Parse(payload));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_inputErrorsLogged++ < MaxInputErrorsLogged) Log.Warn($"Input descartado: {ex.Message}");
        }
    }
}
