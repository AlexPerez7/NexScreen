using System.IO.Pipes;
using System.Text;
using System.Xml.Linq;

namespace NexScreen.Core.Display;

/// <summary>
/// Configuración y control del Virtual Display Driver
/// (https://github.com/VirtualDrivers/Virtual-Display-Driver).
/// </summary>
internal static class VddSettings
{
    public const string DefaultPath = @"C:\VirtualDisplayDriver\vdd_settings.xml";
    private const string PipeName = "MTTVirtualDisplayPipe";

    /// <summary>
    /// Agrega la resolución como preferida (primera de la lista) si todavía no está.
    /// Devuelve true si el archivo cambió y hay que recargar el driver.
    /// </summary>
    public static bool EnsureResolution(int width, int height, int refreshRate, string path = DefaultPath)
    {
        var document = LoadOrRecreate(path);
        var resolutions = document.Root!.Element("resolutions")!;

        var exists = resolutions.Elements("resolution").Any(r =>
            (int?)r.Element("width") == width
            && (int?)r.Element("height") == height
            && (int?)r.Element("refresh_rate") == refreshRate);
        if (exists) return false;

        resolutions.AddFirst(new XElement("resolution",
            new XElement("width", width),
            new XElement("height", height),
            new XElement("refresh_rate", refreshRate)));
        Save(document, path);
        return true;
    }

    /// <summary>
    /// Lee la configuración. Si falta, no se puede interpretar o no tiene &lt;resolutions&gt; (una
    /// reinstalación o una edición a mano pueden dejarla así) la recrea con la plantilla del script
    /// de instalación; la copia dañada queda como ".bad".
    /// </summary>
    private static XDocument LoadOrRecreate(string path)
    {
        string reason;
        if (!File.Exists(path))
        {
            reason = "no existe";
        }
        else
        {
            try
            {
                var document = XDocument.Load(path, LoadOptions.PreserveWhitespace);
                if (document.Root?.Element("resolutions") is not null) return document;
                reason = "no tiene <resolutions>";
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException)
            {
                reason = $"está dañado ({ex.Message})";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"No se pudo leer {path}: {ex.Message}", ex);
            }
        }

        Log.Warn($"{path} {reason}: se recrea con la configuración básica");
        if (File.Exists(path) && SafeFile.Quarantine(path) is { } bad) Log.Warn($"La copia anterior quedó en {bad}");
        return XDocument.Parse(Template, LoadOptions.PreserveWhitespace);
    }

    private static void Save(XDocument document, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = new MemoryStream();
            document.Save(stream);
            SafeFile.WriteAllBytes(path, stream.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Casi siempre es falta de permisos: la carpeta la crea el instalador como administrador.
            throw new InvalidOperationException(
                $"Sin permiso de escritura en {Path.GetDirectoryName(path)} (no se pudo guardar {Path.GetFileName(path)}): {ex.Message}", ex);
        }
    }

    /// <summary>La misma configuración mínima que escribe scripts\install-virtual-display.ps1.</summary>
    internal const string Template = """
        <?xml version="1.0" encoding="utf-8"?>
        <!-- Recreado por NexScreen. nexscreen-host agrega la resolución de cada tablet que se conecta. -->
        <vdd_settings>
            <monitors>
                <count>1</count>
            </monitors>
            <gpu>
                <friendlyname>default</friendlyname>
            </gpu>
            <global>
                <g_refresh_rate>60</g_refresh_rate>
            </global>
            <resolutions>
                <resolution><width>2304</width><height>1440</height><refresh_rate>60</refresh_rate></resolution>
                <resolution><width>2560</width><height>1600</height><refresh_rate>60</refresh_rate></resolution>
                <resolution><width>1920</width><height>1200</height><refresh_rate>60</refresh_rate></resolution>
                <resolution><width>1920</width><height>1080</height><refresh_rate>60</refresh_rate></resolution>
            </resolutions>
            <logging>
                <SendLogsThroughPipe>true</SendLogsThroughPipe>
                <logging>false</logging>
                <debuglogging>false</debuglogging>
            </logging>
            <colour>
                <SDR10bit>false</SDR10bit>
                <HDRPlus>false</HDRPlus>
                <ColourFormat>RGB</ColourFormat>
            </colour>
            <cursor>
                <HardwareCursor>true</HardwareCursor>
                <CursorMaxX>128</CursorMaxX>
                <CursorMaxY>128</CursorMaxY>
                <AlphaCursorSupport>true</AlphaCursorSupport>
                <XorCursorSupportLevel>2</XorCursorSupportLevel>
            </cursor>
            <edid>
                <CustomEdid>false</CustomEdid>
                <PreventSpoof>false</PreventSpoof>
                <EdidCeaOverride>false</EdidCeaOverride>
            </edid>
        </vdd_settings>
        """;

    /// <summary>
    /// Envía un comando al driver por su named pipe (abierto a todos los usuarios, no requiere admin).
    /// Comandos útiles: RELOAD_DRIVER, PING. Ver HandleClient en Driver.cpp.
    /// </summary>
    public static async Task SendCommandAsync(string command, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
        await pipe.ConnectAsync(2000, ct).ConfigureAwait(false);
        var bytes = Encoding.Unicode.GetBytes(command);
        await pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }
}
