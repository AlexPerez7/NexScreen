using System.Diagnostics;

namespace NexScreen.Core.Net;

/// <summary>Una red a la que está conectado el PC y la categoría que Windows le dio.</summary>
internal sealed record NetworkInfo(string Category, string Name, string Interface, bool IsVirtual = false)
{
    public bool IsPublic => Category.Equals("Public", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Consulta el perfil de las redes del PC. Las reglas del firewall de NexScreen son solo para redes
/// Privadas y de Dominio: en una red Pública la tablet no puede conectarse por WiFi y el host no
/// ve ningún error (por USB no afecta).
/// </summary>
internal static class NetworkProfile
{
    private const string Script =
        "Get-NetConnectionProfile | ForEach-Object { " +
        "$a = Get-NetAdapter -InterfaceIndex $_.InterfaceIndex -ErrorAction SilentlyContinue; " +
        "\"$($_.NetworkCategory)|$($_.Name)|$($_.InterfaceAlias)|$($a.Virtual)\" }";

    /// <summary>
    /// Interpreta la salida del script: una red por línea, con "categoría|nombre|interfaz|virtual".
    /// </summary>
    public static IReadOnlyList<NetworkInfo> Parse(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('|', 4))
            .Where(parts => parts.Length >= 3 && parts[0].Length > 0)
            .Select(parts => new NetworkInfo(
                parts[0].Trim(), parts[1].Trim(), parts[2].Trim(),
                parts.Length == 4 && parts[3].Trim().Equals("True", StringComparison.OrdinalIgnoreCase)))
            .ToList();

    /// <summary>
    /// Las redes Públicas entre las conectadas. Los adaptadores virtuales (VPN, VirtualBox, Hyper-V)
    /// no cuentan: la tablet nunca llega por ahí y darían falsos avisos.
    /// </summary>
    public static IReadOnlyList<NetworkInfo> PublicOnes(IEnumerable<NetworkInfo> networks) =>
        networks.Where(n => n.IsPublic && !n.IsVirtual).ToList();

    /// <summary>
    /// Redes conectadas ahora. Devuelve null si no se pudo consultar (así no se avisa por error).
    /// </summary>
    public static async Task<IReadOnlyList<NetworkInfo>?> QueryAsync(CancellationToken ct)
    {
        try
        {
            var startInfo = new ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(Script);

            using var process = Process.Start(startInfo);
            if (process is null) return null;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? Parse(output) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Debug($"No se pudo consultar el perfil de red: {ex.Message}");
            return null;
        }
    }
}
