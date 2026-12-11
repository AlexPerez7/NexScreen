using System.ComponentModel;
using System.Diagnostics;
using NexScreen.Core;
using NexScreen.Core.Display;
using NexScreen.Core.Net;
using NexScreen.Core.Security;
using NexScreen.Core.Update;
using NexScreen.Core.Usb;

namespace NexScreen.Tray;

/// <summary>
/// Ícono de NexScreen en la bandeja del sistema: mantiene el servidor corriendo, muestra el estado
/// y permite cambiar las preferencias. Los eventos del servidor llegan desde hilos de fondo y se
/// pasan al hilo de la interfaz.
/// </summary>
internal sealed class TrayContext : ApplicationContext, IStreamObserver, IUsbObserver
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan FirstUpdateCheckDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(24);

    private static readonly Version CurrentVersion =
        typeof(TrayContext).Assembly.GetName().Version ?? new Version(0, 0, 0);

    private static readonly string AppVersion = CurrentVersion.ToString(3);

    private static readonly string UpdatesDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexScreen", "updates");

    private readonly SynchronizationContext _ui = new WindowsFormsSynchronizationContext();
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly PairedDevices _paired = new();
    private readonly TrayIcons _icons = new();
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _status = new() { Enabled = false };
    private readonly ToolStripMenuItem _startWithWindows;

    private CancellationTokenSource? _serverCts;
    private Task? _serverTask;
    private volatile StreamServer? _server;

    // La autoconexión USB vive mientras viva la bandeja (no se reinicia con el servidor): así no
    // vuelve a abrir la app en una tablet que ya estaba enchufada y se está reconectando sola.
    private readonly CancellationTokenSource _appCts = new();
    private UsbAutoConnector? _usb;
    private Task _usbTask = Task.CompletedTask;
    private string? _device;
    private bool _exiting;

    // Actualizaciones: la versión nueva encontrada (si hay) y su opción del menú.
    private readonly UpdateClient _updates = new(AppVersion);
    private readonly ToolStripMenuItem _installUpdate = new() { Visible = false };
    private UpdateRelease? _availableUpdate;
    private bool _updating;
    private bool _repairing;
    private bool _repairOffered;
    // Si la tablet se reconecta fallando por el mismo motivo, un solo globo cada 5 minutos.
    private readonly NoticeThrottle _failureNotices = new(TimeSpan.FromMinutes(5));
    private Action? _balloonClick;
    private PairingForm? _pairingForm;
    private CancellationTokenSource? _autoUpdateCts;

    // Red Pública: el firewall de NexScreen no la cubre y la tablet no puede conectarse por WiFi.
    private readonly ToolStripMenuItem _publicNetwork = new() { Visible = false };
    private CancellationTokenSource? _networkCheckCts;
    private string? _lastPublicNetworks;

    public TrayContext()
    {
        if (!_settings.StartupConfigured)
        {
            StartupRegistration.Set(true);
            _settings.StartupConfigured = true;
            _settings.Save();
            Log.Info("NexScreen se configuró para iniciar con Windows");
        }
        else if (StartupRegistration.PointsElsewhere)
        {
            // El usuario quiere iniciar con Windows: que sea con este NexScreen.exe.
            StartupRegistration.Set(true);
            Log.Info($"Inicio con Windows actualizado a {Environment.ProcessPath}");
        }

        _startWithWindows = new ToolStripMenuItem("Iniciar con Windows", null, (_, _) => ToggleStartWithWindows())
        {
            Checked = StartupRegistration.IsEnabled,
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        _publicNetwork.Click += (_, _) => OpenNetworkSettings();
        menu.Items.Add(_publicNetwork);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(ModeMenu());
        menu.Items.Add(PositionMenu());
        menu.Items.Add(QualityMenu());
        menu.Items.Add(ScaleMenu());
        menu.Items.Add(new ToolStripMenuItem("Enviar el audio del PC al dispositivo", null, async (s, _) => await ToggleAudioAsync((ToolStripMenuItem)s!))
        {
            Checked = _settings.Audio,
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Abrir NexScreen en el dispositivo (USB)", null, async (_, _) => await ConnectUsbNowAsync()));
        menu.Items.Add(new ToolStripMenuItem("Reparar monitor virtual", null, async (_, _) => await RepairVirtualDisplayAsync()));
        menu.Items.Add(PairedDevicesMenu());
        menu.Items.Add(_startWithWindows);
        menu.Items.Add(new ToolStripMenuItem("Abrir el registro", null, (_, _) => OpenLog()));
        menu.Items.Add(new ToolStripMenuItem($"Buscar actualizaciones (versión {AppVersion})", null, async (_, _) => await CheckForUpdateAsync(manual: true)));
        menu.Items.Add(new ToolStripMenuItem("Buscar actualizaciones automáticamente", null, (s, _) => ToggleAutoUpdates((ToolStripMenuItem)s!))
        {
            Checked = _settings.CheckForUpdates,
            ToolTipText = "Consulta GitHub una vez al día. Es la única conexión a internet de NexScreen.",
        });
        _installUpdate.Click += async (_, _) => await InstallUpdateAsync();
        menu.Items.Add(_installUpdate);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Salir", null, async (_, _) => await ExitAsync()));

        _notifyIcon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _notifyIcon.DoubleClick += (_, _) => ShowStatusBalloon();
        _notifyIcon.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
        SetState(TrayState.Waiting, "Iniciando…");

        _ = StartServerAsync();
        if (_settings.CheckForUpdates) StartAutoUpdates();
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        ScheduleNetworkCheck(TimeSpan.FromSeconds(2));
    }

    // ---- Red ----

    private void OnNetworkChanged(object? sender, EventArgs e) => ScheduleNetworkCheck(TimeSpan.FromSeconds(4));

    /// <summary>Windows dispara varios eventos seguidos al cambiar de red: se espera y se consulta una vez.</summary>
    private void ScheduleNetworkCheck(TimeSpan delay)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_appCts.Token);
        Interlocked.Exchange(ref _networkCheckCts, cts)?.Cancel();
        _ = CheckNetworkAsync(delay, cts.Token);
    }

    private async Task CheckNetworkAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            var networks = await NetworkProfile.QueryAsync(ct).ConfigureAwait(false);
            if (networks is null) return;
            var publicOnes = NetworkProfile.PublicOnes(networks);
            _ui.Post(_ => ShowNetworkWarning(publicOnes), null);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ShowNetworkWarning(IReadOnlyList<NetworkInfo> publicOnes)
    {
        if (_exiting) return;
        if (publicOnes.Count == 0)
        {
            _publicNetwork.Visible = false;
            _lastPublicNetworks = null;
            return;
        }

        var names = string.Join(", ", publicOnes.Select(n => $"\"{n.Name}\""));
        _publicNetwork.Text = $"⚠ La red {names} es Pública: el dispositivo no podrá conectarse por WiFi (clic para cambiarla)";
        _publicNetwork.Visible = true;
        if (names == _lastPublicNetworks) return;

        // Un globo solo cuando aparece una red Pública nueva, no en cada consulta.
        _lastPublicNetworks = names;
        Log.Warn($"La red {names} está marcada como Pública: el firewall de NexScreen no la cubre y el WiFi no funcionará (por USB sí)");
        ShowBalloon(10000, "NexScreen: red Pública",
            $"La red {names} es Pública, así que el dispositivo no podrá conectarse por WiFi. Haz clic para cambiarla a Privada.",
            ToolTipIcon.Warning, OpenNetworkSettings);
    }

    private static void OpenNetworkSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:network") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"No se pudo abrir la configuración de red: {ex.Message}");
        }
    }

    // ---- Menú ----

    private ToolStripMenuItem ModeMenu() => RadioMenu("Modo",
        [
            ("Extender el escritorio (monitor nuevo)", ScreenMode.Extend),
            ("Espejar la pantalla principal", ScreenMode.Mirror),
        ],
        () => _settings.Mode == ScreenMode.Mirror ? ScreenMode.Mirror : ScreenMode.Extend,
        mode => _settings.Mode = mode);

    private ToolStripMenuItem PositionMenu() => RadioMenu<DisplayPosition?>("Posición del dispositivo",
        [
            ("Donde la dejé la última vez", null),
            ("A la izquierda", DisplayPosition.Left),
            ("A la derecha", DisplayPosition.Right),
            ("Arriba", DisplayPosition.Above),
            ("Abajo", DisplayPosition.Below),
        ],
        () => _settings.Position,
        position => _settings.Position = position);

    private ToolStripMenuItem QualityMenu() => RadioMenu("Calidad",
        [
            ("Alta", Quality.High),
            ("Normal", Quality.Normal),
            ("Ahorro (para WiFi lento)", Quality.Saver),
        ],
        () => _settings.Quality,
        quality => _settings.Quality = quality);

    private ToolStripMenuItem ScaleMenu() => RadioMenu<int?>("Escala del dispositivo",
        [
            ("Automática (según su pantalla, recomendada)", AppSettings.AutoScale),
            ("100 % (texto más chico, más espacio)", 100),
            ("125 %", 125),
            ("150 %", 150),
            ("175 %", 175),
            ("200 % (texto más grande)", 200),
            ("No cambiarla (la elijo en Configuración de Windows)", null),
        ],
        () => _settings.TabletScale,
        scale => _settings.TabletScale = scale);

    /// <summary>Submenú de opciones excluyentes. Cambiar la opción guarda y reinicia el servidor.</summary>
    private ToolStripMenuItem RadioMenu<T>(string title, (string Text, T Value)[] options, Func<T> current, Action<T> apply)
    {
        var menu = new ToolStripMenuItem(title);
        foreach (var (text, value) in options)
        {
            var item = new ToolStripMenuItem(text) { Tag = value };
            item.Click += async (_, _) =>
            {
                if (EqualityComparer<T>.Default.Equals(current(), value)) return;
                apply(value);
                _settings.Save();
                await RestartServerAsync();
            };
            menu.DropDownItems.Add(item);
        }

        menu.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in menu.DropDownItems)
            {
                item.Checked = EqualityComparer<T>.Default.Equals((T)item.Tag!, current());
            }
        };
        return menu;
    }

    /// <summary>Dispositivos emparejados por WiFi; elegir una la olvida (tendrá que volver a ingresar el PIN).</summary>
    private ToolStripMenuItem PairedDevicesMenu()
    {
        var menu = new ToolStripMenuItem("Dispositivos emparejados (WiFi)");
        menu.DropDownItems.Add(new ToolStripMenuItem("Ninguno") { Enabled = false });
        menu.DropDownOpening += (_, _) =>
        {
            menu.DropDownItems.Clear();
            var devices = _paired.All;
            if (devices.Count == 0)
            {
                menu.DropDownItems.Add(new ToolStripMenuItem("Ninguno") { Enabled = false });
                return;
            }

            foreach (var device in devices.OrderBy(d => d.Name))
            {
                var item = new ToolStripMenuItem($"Olvidar {device.Name} (emparejado el {device.PairedAt:dd-MM-yyyy})");
                item.Click += (_, _) =>
                {
                    _paired.Remove(device.Fingerprint);
                    Log.Info($"Se olvidó el dispositivo {device.Name}");
                    ShowBalloon(5_000, "Dispositivo olvidado",
                        $"{device.Name} tendrá que volver a ingresar el código para conectarse por WiFi.", ToolTipIcon.Info);
                };
                menu.DropDownItems.Add(item);
            }
        };
        return menu;
    }

    private void ToggleStartWithWindows()
    {
        StartupRegistration.Set(!StartupRegistration.IsEnabled);
        _startWithWindows.Checked = StartupRegistration.IsEnabled;
    }

    private static void OpenLog()
    {
        if (Log.FilePath is { } path && File.Exists(path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    // ---- Servidor ----

    private async Task StartServerAsync()
    {
        var options = _settings.ToHostOptions();
        var error = await Task.Run(() => HostStartup.Prepare(options));
        if (error is not null)
        {
            Log.Error(error);
            SetState(TrayState.Error, "No se pudo iniciar");
            ShowBalloon(10_000, "NexScreen no pudo iniciar", error, ToolTipIcon.Error);
            return;
        }

        var cts = new CancellationTokenSource();
        _serverCts = cts;
        SetState(TrayState.Waiting, "Esperando un dispositivo");

        var server = new StreamServer(options, this, _paired);
        var discovery = new DiscoveryResponder(options.Port, AppVersion);
        _server = server;
        _serverTask = Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(server.RunAsync(cts.Token), discovery.RunAsync(cts.Token));
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (!cts.IsCancellationRequested)
            {
                Log.Error($"El servidor se detuvo: {ex}");
                _ui.Post(_ =>
                {
                    SetState(TrayState.Error, "El servidor se detuvo");
                    ShowBalloon(10_000, "NexScreen se detuvo", ex.Message, ToolTipIcon.Error);
                }, null);
            }
        });

        if (_usb is null) StartUsbAutoConnect(options.Port);

        // Si el driver quedó roto o desapareció (típico tras actualizar Windows), ofrecer arreglarlo ahora.
        // Quien eligió siempre espejo no lo necesita.
        var driver = await Task.Run(VirtualDisplayDriver.Check);
        if (driver != DriverState.Working && _settings.Mode != ScreenMode.Mirror) OfferRepair(driver);
    }

    /// <summary>
    /// Pregunta una vez si se repara (o reinstala) el monitor virtual (pide permisos de administrador,
    /// por eso no se hace sin confirmar). Si el usuario dice que no, las veces siguientes solo se
    /// muestra el globo; con el driver desinstalado la negativa se recuerda entre ejecuciones.
    /// </summary>
    private void OfferRepair(DriverState state)
    {
        if (_repairOffered || _repairing || _exiting) return;
        if (state == DriverState.NotInstalled && _settings.DriverInstallDeclined) return;
        _repairOffered = true;
        var message = state == DriverState.NotInstalled
            ? "El monitor virtual de NexScreen no está instalado (puede haberlo quitado una actualización de Windows), " +
              "así que el dispositivo no puede extender el escritorio.\n\n" +
              "¿Quieres instalarlo de nuevo ahora? Windows te pedirá permiso de administrador."
            : "El monitor virtual de NexScreen no está funcionando (suele pasar después de actualizar Windows), " +
              "así que el dispositivo no puede extender el escritorio.\n\n" +
              "¿Quieres repararlo ahora? Windows te pedirá permiso de administrador.";
        var answer = MessageBox.Show(
            message, "NexScreen", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
        if (answer == DialogResult.Yes)
        {
            _ = RepairVirtualDisplayAsync();
        }
        else if (state == DriverState.NotInstalled)
        {
            _settings.DriverInstallDeclined = true;
            _settings.Save();
        }
    }

    private void StartUsbAutoConnect(int port)
    {
        var adbPath = ToolLocator.Find("adb");
        if (!ToolLocator.Runs(adbPath, "version"))
        {
            Log.Warn("No se encontró adb: la autoconexión USB está desactivada");
            return;
        }

        var usb = new UsbAutoConnector(
            new AdbClient(adbPath), port, () => _server?.HasActiveSession ?? false, this, ToolLocator.BundledApk(), ToolLocator.BundledApkVersionCode());
        _usb = usb;
        _usbTask = Task.Run(async () =>
        {
            try
            {
                await usb.RunAsync(_appCts.Token);
            }
            catch (OperationCanceledException) when (_appCts.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log.Error($"La autoconexión USB se detuvo: {ex}");
            }
        });
    }

    private async Task ConnectUsbNowAsync()
    {
        if (_usb is null)
        {
            ShowBalloon(5_000, "NexScreen", "La autoconexión USB no está disponible (no se encontró adb).", ToolTipIcon.Warning);
            return;
        }

        await Task.Run(() => _usb.ConnectNowAsync(CancellationToken.None));
    }

    private async Task StopServerAsync()
    {
        if (_serverCts is null || _serverTask is null) return;
        await _serverCts.CancelAsync();
        // Esperar a que la sesión quite el monitor virtual antes de seguir.
        await Task.WhenAny(_serverTask, Task.Delay(StopTimeout));
        _serverCts.Dispose();
        (_serverCts, _serverTask, _server) = (null, null, null);
    }

    private async Task RestartServerAsync()
    {
        SetState(TrayState.Waiting, "Aplicando cambios…");
        await StopServerAsync();
        await StartServerAsync();
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _notifyIcon.Visible = false;
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        await _appCts.CancelAsync();
        await StopServerAsync();
        await Task.WhenAny(_usbTask, Task.Delay(StopTimeout));
        _notifyIcon.Dispose();
        _icons.Dispose();
        ExitThread();
    }

    // ---- Actualizaciones ----

    private void StartAutoUpdates()
    {
        _autoUpdateCts = CancellationTokenSource.CreateLinkedTokenSource(_appCts.Token);
        _ = CheckForUpdatesPeriodicallyAsync(_autoUpdateCts.Token);
    }

    private async Task ToggleAudioAsync(ToolStripMenuItem item)
    {
        _settings.Audio = !_settings.Audio;
        _settings.Save();
        item.Checked = _settings.Audio;
        Log.Info($"Audio del PC en el dispositivo: {(_settings.Audio ? "activado" : "desactivado")}");
        await RestartServerAsync();
    }

    private void ToggleAutoUpdates(ToolStripMenuItem item)
    {
        _settings.CheckForUpdates = !_settings.CheckForUpdates;
        _settings.Save();
        item.Checked = _settings.CheckForUpdates;
        if (_settings.CheckForUpdates)
        {
            StartAutoUpdates();
        }
        else
        {
            _autoUpdateCts?.Cancel();
            _autoUpdateCts = null;
        }
        Log.Info($"Búsqueda automática de actualizaciones: {(_settings.CheckForUpdates ? "activada" : "desactivada")}");
    }

    private async Task CheckForUpdatesPeriodicallyAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(FirstUpdateCheckDelay, token);
            while (true)
            {
                await CheckForUpdateAsync(manual: false);
                await Task.Delay(UpdateCheckInterval, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Consulta GitHub. Si hay una versión nueva muestra la opción para instalarla y la avisa con un
    /// globo (una sola vez por versión si la búsqueda es automática).
    /// </summary>
    private async Task CheckForUpdateAsync(bool manual)
    {
        if (_updating) return;
        UpdateRelease? release;
        try
        {
            release = await _updates.GetLatestAsync(_appCts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (_appCts.IsCancellationRequested) return;
            Log.Warn($"No se pudo buscar actualizaciones: {ex.Message}");
            if (manual) ShowBalloon(5_000, "NexScreen", "No se pudo consultar si hay una versión nueva. Revisa la conexión a internet.", ToolTipIcon.Warning);
            return;
        }

        if (release is null || !release.IsNewerThan(CurrentVersion))
        {
            if (manual) ShowBalloon(5_000, "NexScreen está al día", $"Tienes la última versión ({AppVersion}).", ToolTipIcon.Info);
            return;
        }

        var version = release.Version.ToString(3);
        if (_availableUpdate?.Version != release.Version) Log.Info($"Hay una versión nueva de NexScreen: {version}");
        _availableUpdate = release;
        _installUpdate.Text = $"Instalar la versión {version}";
        _installUpdate.Visible = true;

        if (manual || _settings.NotifiedUpdate != version)
        {
            _settings.NotifiedUpdate = version;
            _settings.Save();
            ShowBalloon(15_000, $"NexScreen {version} disponible",
                "Haz clic aquí para instalarla (o usa la opción del menú de NexScreen).", ToolTipIcon.Info,
                () => _ = InstallUpdateAsync());
        }
    }

    /// <summary>
    /// Descarga el instalador, detiene el servidor (para quitar el monitor virtual antes de que el
    /// instalador cierre la app) y lo ejecuta en modo silencioso. El instalador vuelve a abrir
    /// NexScreen al terminar (<c>/RELAUNCH=1</c>). Si el usuario cancela el permiso de
    /// administrador, el servidor vuelve a arrancar y no pasa nada.
    /// </summary>
    private async Task InstallUpdateAsync()
    {
        if (_availableUpdate is not { } release || _updating || _exiting) return;
        _updating = true;
        var version = release.Version.ToString(3);
        var previousStatus = _status.Text ?? "";
        _installUpdate.Enabled = false;
        _installUpdate.Text = $"Descargando la versión {version}…";

        try
        {
            string installer;
            try
            {
                DeleteOldInstallers(release.InstallerName);
                installer = await _updates.DownloadAsync(release, UpdatesDirectory, _appCts.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException
                                           or TaskCanceledException)
            {
                if (_appCts.IsCancellationRequested) return;
                Log.Error($"No se pudo descargar la versión {version}: {ex.Message}");
                ShowBalloon(8_000, "No se pudo descargar la actualización", ex.Message, ToolTipIcon.Error);
                return;
            }

            Log.Info($"Instalando la versión {version} ({installer})");
            SetState(TrayState.Waiting, $"Instalando la versión {version}…");
            await StopServerAsync();
            try
            {
                // UseShellExecute: el instalador pide permisos de administrador (UAC).
                Process.Start(new ProcessStartInfo(installer, "/SILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH=1")
                {
                    UseShellExecute = true,
                });
            }
            catch (Win32Exception ex)
            {
                // 1223: el usuario canceló el pedido de permisos.
                if (ex.NativeErrorCode != 1223)
                {
                    Log.Error($"No se pudo ejecutar el instalador: {ex.Message}");
                    ShowBalloon(8_000, "No se pudo instalar la actualización", ex.Message, ToolTipIcon.Error);
                }
                else
                {
                    Log.Info("Se canceló la instalación de la actualización");
                }

                SetState(TrayState.Waiting, previousStatus);
                await StartServerAsync();
                return;
            }

            await ExitAsync();
        }
        finally
        {
            _updating = false;
            if (!_exiting)
            {
                _installUpdate.Enabled = true;
                _installUpdate.Text = $"Instalar la versión {version}";
            }
        }
    }

    private static void DeleteOldInstallers(string keep)
    {
        if (!Directory.Exists(UpdatesDirectory)) return;
        foreach (var file in Directory.EnumerateFiles(UpdatesDirectory))
        {
            if (string.Equals(Path.GetFileName(file), keep, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    // ---- Estado ----

    /// <summary>Muestra un globo. <paramref name="onClick"/> se ejecuta si el usuario hace clic en él.</summary>
    private void ShowBalloon(int timeout, string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        _balloonClick = onClick;
        _notifyIcon.ShowBalloonTip(timeout, title, text, icon);
    }

    private void SetState(TrayState state, string text)
    {
        _status.Text = text;
        _notifyIcon.Icon = _icons[state];
        // El tooltip de NotifyIcon admite como máximo 127 caracteres.
        var tooltip = $"NexScreen: {text}";
        _notifyIcon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
    }

    private void ShowStatusBalloon()
    {
        var text = _device is null
            ? "Conecta una tablet o un celular Android por USB o WiFi y abre la app NexScreen."
            : _status.Text ?? "";
        ShowBalloon(5_000, "NexScreen", text, ToolTipIcon.Info);
    }

    void IStreamObserver.OnClientConnected(string device, int width, int height) => _ui.Post(_ =>
    {
        _device = device;
        VirtualDisplayWatchdog.Start();
        SetState(TrayState.Connected, $"Conectado: {device} ({width}×{height})");
        ShowBalloon(3_000, "Dispositivo conectado", device, ToolTipIcon.None);
    }, null);

    void IStreamObserver.OnStats(StreamStats stats) => _ui.Post(_ =>
    {
        if (_device is null) return;
        var text = $"Conectado: {_device} · {stats.Fps:F0} fps · {stats.Mbps:F1} Mbps";
        if (stats.BitrateMbps < stats.MaxBitrateMbps) text += $" (red lenta: máx {stats.BitrateMbps} Mbps)";
        SetState(TrayState.Connected, text);
    }, null);

    void IStreamObserver.OnClientDisconnected(string? reason) => _ui.Post(_ =>
    {
        if (_exiting) return;
        var device = _device;
        _device = null;
        SetState(TrayState.Waiting, "Esperando un dispositivo");
        if (reason is not null && device is not null && _failureNotices.ShouldShow(reason, DateTime.UtcNow))
        {
            ShowBalloon(5_000, "Dispositivo desconectado", reason, ToolTipIcon.Warning);
        }
    }, null);

    void IStreamObserver.OnVirtualDisplayFailed(string reason) => _ui.Post(_ =>
    {
        if (_exiting || !_failureNotices.ShouldShow("virtual-display:" + reason, DateTime.UtcNow)) return;
        ShowBalloon(10_000, "No se pudo extender el escritorio",
            $"{reason}. El dispositivo muestra un espejo. Haz clic para abrir el registro.",
            ToolTipIcon.Warning, onClick: OpenLog);
    }, null);

    void IStreamObserver.OnPairingStarted(string device, string pin, CancellationTokenSource cancel) => _ui.Post(_ =>
    {
        if (_exiting) return;
        _pairingForm?.CloseQuietly();
        _pairingForm = new PairingForm(device, pin, cancel);
        _pairingForm.Show();
    }, null);

    void IStreamObserver.OnPairingFinished(string device, bool paired) => _ui.Post(_ =>
    {
        _pairingForm?.CloseQuietly();
        _pairingForm = null;
        if (paired)
        {
            ShowBalloon(5_000, "Dispositivo emparejado", $"{device} ya puede conectarse por WiFi sin código.", ToolTipIcon.Info);
        }
    }, null);

    void IStreamObserver.OnVirtualDisplayUnavailable(DriverState state) => _ui.Post(_ =>
    {
        if (_exiting) return;
        if (!_repairOffered && !(state == DriverState.NotInstalled && _settings.DriverInstallDeclined))
        {
            OfferRepair(state);
            return;
        }

        // Un solo globo cada 5 minutos aunque el dispositivo se reconecte sin parar.
        if (!_failureNotices.ShouldShow("driver:" + state, DateTime.UtcNow)) return;
        ShowBalloon(15_000,
            state == DriverState.NotInstalled ? "Falta el monitor virtual" : "El monitor virtual no funciona",
            state == DriverState.NotInstalled
                ? "El driver no está instalado, así que el dispositivo no puede extender el escritorio. Haz clic aquí para instalarlo de nuevo."
                : "El driver está instalado pero no responde, así que el dispositivo no puede extender el escritorio. Haz clic aquí para repararlo.",
            ToolTipIcon.Warning, onClick: () => _ = RepairVirtualDisplayAsync());
    }, null);

    /// <summary>
    /// Reinicia el driver del monitor virtual (pide permisos de administrador) y, si había una
    /// conexión en espejo por su culpa, la corta para que el dispositivo se reconecte ya extendido.
    /// </summary>
    private async Task RepairVirtualDisplayAsync()
    {
        if (_repairing) return;
        _repairing = true;
        try
        {
            var state = await Task.Run(VirtualDisplayDriver.Check);
            if (state == DriverState.Working)
            {
                ShowBalloon(5_000, "NexScreen", "El monitor virtual ya funciona; no hace falta repararlo.", ToolTipIcon.Info);
                return;
            }

            // Sin dispositivo del driver no hay nada que reiniciar: hay que reinstalarlo.
            var reinstall = state == DriverState.NotInstalled;
            ShowBalloon(8_000, "NexScreen",
                reinstall ? "Instalando el monitor virtual… acepta el permiso de administrador."
                          : "Reparando el monitor virtual… acepta el permiso de administrador.",
                ToolTipIcon.Info);
            var result = reinstall
                ? await VirtualDisplayDriver.InstallAsync(_appCts.Token)
                : await VirtualDisplayDriver.RepairAsync(_appCts.Token);
            switch (result)
            {
                case RepairResult.Repaired:
                    _repairOffered = false; // si vuelve a caerse más adelante, se pregunta de nuevo
                    if (_settings.DriverInstallDeclined)
                    {
                        _settings.DriverInstallDeclined = false;
                        _settings.Save();
                    }

                    var server = _server;
                    var reconnect = server?.HasActiveSession == true;
                    if (reconnect) await server!.EndSessionAsync();
                    ShowBalloon(8_000, reinstall ? "Monitor virtual instalado" : "Monitor virtual reparado",
                        reconnect ? "Se cerró la conexión: vuelve a conectar el dispositivo para extender el escritorio."
                                  : "Ya puedes conectar el dispositivo.",
                        ToolTipIcon.Info);
                    break;
                case RepairResult.Cancelled:
                    ShowBalloon(5_000, "NexScreen", "Cancelado: hace falta el permiso de administrador.", ToolTipIcon.Warning);
                    break;
                case RepairResult.InstallerMissing:
                    ShowBalloon(12_000, "No se pudo instalar el monitor virtual",
                        "Falta la carpeta \"driver\" de NexScreen. Vuelve a ejecutar el instalador de NexScreen.",
                        ToolTipIcon.Error);
                    break;
                default:
                    ShowBalloon(12_000, reinstall ? "No se pudo instalar el monitor virtual" : "No se pudo reparar el monitor virtual",
                        reinstall ? "El driver sigue sin aparecer. Abre el registro de NexScreen o reinicia el PC y vuelve a intentarlo."
                                  : "El driver sigue sin responder. Reinicia el PC o vuelve a ejecutar el instalador de NexScreen.",
                        ToolTipIcon.Error);
                    break;
            }
        }
        catch (OperationCanceledException) when (_appCts.IsCancellationRequested)
        {
        }
        finally
        {
            _repairing = false;
        }
    }

    void IUsbObserver.OnTabletLaunched(string device) => _ui.Post(_ =>
    {
        if (_device is null) SetState(TrayState.Waiting, $"Abriendo NexScreen en {device}…");
    }, null);

    void IUsbObserver.OnTabletUnauthorized(string device) => _ui.Post(_ =>
        ShowBalloon(10_000, "Autoriza la depuración USB",
            $"En la pantalla de {device} acepta \"Permitir depuración USB\" (marca \"Permitir siempre\").",
            ToolTipIcon.Warning), null);

    void IUsbObserver.OnAppMissing(string device) => _ui.Post(_ =>
        ShowBalloon(10_000, "Falta la app en el dispositivo",
            $"Instala la app NexScreen en {device} para usarla como monitor.", ToolTipIcon.Warning), null);

    void IUsbObserver.OnUsbError(string message) => _ui.Post(_ =>
        ShowBalloon(8_000, "Problema con la conexión USB", message, ToolTipIcon.Warning), null);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _notifyIcon.Dispose();
            _icons.Dispose();
            _serverCts?.Dispose();
            _appCts.Dispose();
            _updates.Dispose();
        }

        base.Dispose(disposing);
    }
}
