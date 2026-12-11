using System.Diagnostics;

namespace NexScreen.Core.Display;

/// <summary>
/// Vigilante del monitor virtual. La app de bandeja lanza una copia de sí misma con
/// <c>--watchdog &lt;pid&gt;</c>; esa copia no tiene ventana, espera a que la bandeja termine y,
/// si se fue sin quitar el monitor virtual (Administrador de tareas, kill, cuelgue), lo quita.
/// Sin él las ventanas quedan en una pantalla fantasma hasta que NexScreen vuelva a abrir.
/// No cubre un corte de luz ni una pantalla azul (ahí no hay quien vigile).
/// </summary>
internal static class VirtualDisplayWatchdog
{
    public const string Argument = "--watchdog";

    /// <summary>Nombre del mutex de la bandeja: si alguien lo tiene, hay otro NexScreen en marcha.</summary>
    public const string TrayMutexName = @"Local\NexScreen.Tray";

    private static int _started;

    /// <summary>Interpreta "--watchdog &lt;pid&gt;". Devuelve false si los argumentos son otros.</summary>
    public static bool TryParseArguments(string[] args, out int parentPid)
    {
        parentPid = 0;
        return args.Length == 2
            && args[0] == Argument
            && int.TryParse(args[1], out parentPid)
            && parentPid > 0;
    }

    /// <summary>
    /// Ejecutable del vigilante: la consola nexscreen-host.exe si está junto al proceso actual (así
    /// se instala), y si no, el propio proceso.
    /// </summary>
    internal static string? ChooseExecutable(string? processPath, Func<string, bool> exists)
    {
        if (processPath is null) return null;
        var sibling = Path.Combine(Path.GetDirectoryName(processPath) ?? "", "nexscreen-host.exe");
        return !string.Equals(sibling, processPath, StringComparison.OrdinalIgnoreCase) && exists(sibling)
            ? sibling
            : processPath;
    }

    /// <summary>Lanza el vigilante de este proceso (una sola vez). Un fallo no afecta a la sesión.</summary>
    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        try
        {
            // Con otro nombre de proceso, un "taskkill /IM NexScreen.exe" no se lo lleva por delante.
            var exe = ChooseExecutable(Environment.ProcessPath, File.Exists);
            if (exe is null) return;

            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(Argument);
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
            Process.Start(startInfo)?.Dispose();
            Log.Debug("Vigilante del monitor virtual iniciado");
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _started, 0);
            Log.Warn($"No se pudo iniciar el vigilante del monitor virtual: {ex.Message}");
        }
    }

    /// <summary>Punto de entrada del proceso vigilante: espera a la bandeja y limpia.</summary>
    public static void Run(int parentPid) =>
        Run(parentPid, WaitForExit, AnotherTrayIsRunning, () => VirtualDisplay.Detach(rememberPosition: true));

    /// <summary>
    /// Espera a que termine <paramref name="parentPid"/> y llama a <paramref name="cleanup"/>, salvo que
    /// ya haya otra bandeja en marcha (esa se encarga del monitor: quitarlo ahora cortaría su sesión).
    /// </summary>
    internal static void Run(int parentPid, Action<int> waitForExit, Func<bool> anotherTrayIsRunning, Action cleanup)
    {
        waitForExit(parentPid);
        // Si el cierre fue normal la bandeja ya quitó el monitor y esto no hace nada; esperar un poco
        // evita pisarla mientras termina de cerrar.
        Thread.Sleep(500);
        if (anotherTrayIsRunning())
        {
            Log.Info("El vigilante del monitor virtual no actúa: hay otro NexScreen en marcha");
            return;
        }

        try
        {
            cleanup();
        }
        catch (Exception ex)
        {
            Log.Warn($"El vigilante no pudo quitar el monitor virtual: {ex.Message}");
        }
    }

    private static void WaitForExit(int pid)
    {
        try
        {
            using var parent = Process.GetProcessById(pid);
            parent.WaitForExit();
        }
        catch (ArgumentException)
        {
            // Ya no existe.
        }
    }

    private static bool AnotherTrayIsRunning()
    {
        if (!Mutex.TryOpenExisting(TrayMutexName, out var mutex)) return false;
        mutex.Dispose();
        return true;
    }
}
