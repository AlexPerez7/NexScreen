using System.Text;

namespace NexScreen.Core;

/// <summary>
/// Escritura de archivos de estado que no deja un archivo a medias si el PC se apaga o el proceso
/// se mata a mitad del guardado, y cuarentena de los que ya están dañados.
/// </summary>
internal static class SafeFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, Utf8NoBom.GetBytes(text));

    /// <summary>Escribe a un archivo temporal y lo cambia por el definitivo en un solo paso.</summary>
    public static void WriteAllBytes(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        try
        {
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>
    /// Aparta un archivo que no se pudo interpretar como "&lt;nombre&gt;.bad" para que el próximo
    /// guardado no lo pise y el usuario pueda recuperarlo. Devuelve la ruta nueva, o null si no pudo.
    /// </summary>
    public static string? Quarantine(string path)
    {
        var bad = path + ".bad";
        try
        {
            File.Move(path, bad, overwrite: true);
            return bad;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"No se pudo apartar {path}: {ex.Message}");
            return null;
        }
    }
}
