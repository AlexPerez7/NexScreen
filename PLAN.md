# Plan: ideas para próximas versiones

Las fases 1 a 4 están terminadas (v0.4.0). Esta es la lista de ideas pendientes, ordenada por
prioridad. Cada una trae notas técnicas para retomarla sin redescubrir el contexto.

Esfuerzo estimado: **S** (horas), **M** (un par de días), **L** (una semana o más).

## Robustez: fallos del entorno (antes que las ideas nuevas)

Surgió del incidente del 2026-12-11 (PC del trabajo, 0.8.0): una actualización de Windows quitó el
dispositivo del driver del monitor virtual. NexScreen pasó a espejo, y al reinstalar el driver el
host entró en un bucle: la tablet se reconectaba cada ~1,6 s y cada intento mostraba un globo
"Dispositivo desconectado". El patrón común: **un estado del sistema que cambia por fuera de
NexScreen (driver, XML, firewall, archivos) se convierte en un error que corta la sesión, y nada
frena los reintentos**. Regla para lo que sigue: si se puede seguir en un modo peor (espejo), se
sigue y se avisa una vez; nunca cortar la sesión por algo que reconectar no arregla.

### R1. Fallo al agregar el monitor virtual = bucle infinito de reconexión — ✅ hecho (sin publicar, 0.8.1)

Implementado: `ClientSession` agrega el monitor antes del CONFIG y, si falla, sigue en espejo con
`notice` (`ExtendFailedNotice`) y avisa por `IStreamObserver.OnVirtualDisplayFailed`; la app reinicia
`reconnectAttempts` con el primer video y espera 1,5 s, 3 s… hasta 10 s. **Sin probar con la
tablet** (solo compila y pasan los tests): falta simular el fallo (p. ej. quitar la resolución del
driver) y ver que sale en espejo con el aviso y sin bucle.

<details><summary>Notas originales</summary>

**Qué pasa:** cualquier excepción en `VirtualDisplay.AttachAsync` (resolución que el driver no
publica, timeout de 10 s tras `RELOAD_DRIVER`, `vdd_settings.xml` ilegible, CCD que falla) termina
la sesión en `StreamServer.RunSessionAsync`. La tablet reintenta y falla igual, sin fin: en
`StreamActivity.onConnected` se pone `reconnectAttempts = 0`, y `onConnected` llega con el CONFIG,
**antes** de que el host intente agregar el monitor. El tope de 20 intentos nunca se alcanza.

**Solución:**
- Host (`ClientSession.RunAsync`): si `AttachAsync` falla, seguir en esa misma sesión en espejo
  con `notice` (como con el driver roto) y avisar una vez en la bandeja (`OnVirtualDisplayUnavailable`
  con el motivo). Recién la próxima conexión vuelve a intentar extender.
- App: poner `reconnectAttempts = 0` recién con el primer cuadro (`onVideoSize`), no con el CONFIG,
  y espaciar los reintentos (1,5 s, 3 s, 6 s… hasta 15 s).
- ✅ Parcial (sin publicar): si el XML ya tiene la resolución pero el driver no la ofrece, el host
  recarga el driver en vez de lanzar el error (`VirtualDisplay.AttachAsync`).

</details>

### R2. Globos repetidos en cada reintento — ✅ hecho (sin publicar, 0.8.1)

Implementado: "conectado" se avisa recién con la sesión lista, y `NoticeThrottle` (5 min, con tests)
filtra los globos repetidos de desconexión y de fallo del monitor virtual. No se hizo el globo
resumen de "varios fallos seguidos": con el filtro alcanza.

<details><summary>Notas originales</summary>

**Qué pasa:** `OnClientConnected` se llama antes de agregar el monitor, así que cada intento
fallido muestra "Dispositivo conectado" y después "Dispositivo desconectado: <motivo>"
(`TrayContext.OnClientDisconnected`). Windows los encola y siguen apareciendo minutos después de
que el problema se resolvió.

**Solución:** avisar "conectado" recién con el primer cuadro enviado; no repetir el mismo motivo de
desconexión dentro de unos minutos (guardar el último motivo y su hora); con varios fallos seguidos,
un solo globo del tipo "El dispositivo no logra conectarse: <motivo>. Clic para ver el registro".

</details>

### R3. Driver desinstalado: espejo silencioso y sin forma de reinstalarlo — ✅ hecho (sin publicar, 0.8.1)

Implementado: `VirtualDisplayDriver.InstallAsync` corre con `runas` el script de `{app}\driver` con
los zips del instalador; "Reparar monitor virtual" lo usa si el dispositivo del driver no existe;
`OnVirtualDisplayUnavailable(DriverState)` avisa también con `NotInstalled` (globo cada 5 min);
`HostStartup.Prepare` ya no se niega a arrancar con `Extend` y sin driver. Con "No" al preguntar,
`DriverInstallDeclined` en `settings.json` evita volver a preguntar al abrir. **Sin probar de punta a
punta** (hace falta desinstalar el driver y aceptar el UAC); solo compila y hay una prueba de los
argumentos.

<details><summary>Notas originales</summary>

**Qué pasa:**
- Con el driver `NotInstalled` y modo Auto, el host sale en espejo sin decir nada en el PC (solo el
  Toast de la tablet). La bandeja solo ofrece reparar cuando está `Broken`.
- "Reparar monitor virtual" con `NotInstalled` solo dice que se reinstale con
  `scripts\install-virtual-display.ps1`, ruta que no existe en una instalación (el script está en
  `C:\Program Files\NexScreen\driver\`).
- Si el usuario eligió "Extender" a mano (`Mode = Extend`) y falta el driver, `HostStartup.Prepare`
  devuelve error y **el servidor no arranca**: ni siquiera queda el espejo.

**Solución:** que "Reparar" también reinstale: correr con `runas` el mismo comando que usa el
`.iss` (`install-virtual-display.ps1 -DriverZip … -NefconZip … -LogPath …` con los zips de
`{app}\driver`) y, al terminar, `RELOAD_DRIVER` + cerrar la sesión para que se reconecte
extendida. Ofrecerlo al arrancar y en la conexión tanto con `Broken` como con `NotInstalled`. Con
`Mode = Extend` y sin driver, arrancar en espejo con aviso en vez de no arrancar.

</details>

### R4. `vdd_settings.xml` faltante, corrupto o sin permisos — Media, S ✅

*Hecho en 0.8.1:* `VddSettings.LoadOrRecreate` (plantilla igual a la del script, copia dañada como
`.bad`); un fallo de escritura lanza `InvalidOperationException` con la causa y R1 lo deja en espejo.
Probado en vivo con la tablet y un XML truncado.

**Qué pasa:** `VddSettings.EnsureResolution` hace `XDocument.Load` sin protección. Si el archivo
falta, está corrupto o perdió el permiso de escritura (una reinstalación del driver lo puede
reescribir), la excepción corta la sesión. `XmlException` ni siquiera está en el filtro de
`RunSessionAsync`: se registra como "Error inesperado". Con R1 eso termina en el bucle.

**Solución:** si no se puede leer, recrearlo con la plantilla del script de instalación; si no se
puede escribir, avisar con la causa ("sin permiso de escritura en C:\VirtualDisplayDriver") y
caer a espejo (R1).

### R5. Sin ffmpeg NexScreen no arranca, aunque el pipeline nativo no lo use — Media, S ✅

*Hecho en 0.8.1:* `HostStartup.Prepare` solo advierte; `VideoStreamer.RunAsync` comprueba ffmpeg en
cada conexión y deja solo `Native` en la cadena (`FfmpegVideoSource.WithoutFfmpeg`).

**Qué pasa:** `HostStartup.Prepare` exige ffmpeg. Si un antivirus lo pone en cuarentena o se borra,
la bandeja queda en "No se pudo iniciar", aunque el encoder nativo (el primero de la cadena)
funcionaría.

**Solución:** convertirlo en advertencia: arrancar y quitar los encoders de ffmpeg de la cadena;
solo fallar en la conexión si ningún encoder arranca, con un mensaje que diga que falta ffmpeg.

### R6. WiFi en una red "Pública": la tablet no encuentra el PC y nadie avisa — Media, S/M ✅

*Hecho en 0.8.1:* `Net/NetworkProfile.cs` consulta `Get-NetConnectionProfile` (al arrancar y
con `NetworkAddressChanged`, con espera de 4 s); la bandeja muestra el aviso en el menú y un globo
por cada red Pública nueva. Se ignoran los adaptadores virtuales: en este PC la VPN de Fortinet
aparece como "Pública" y daba un falso aviso.

**Qué pasa:** las reglas del firewall (`allow-firewall.ps1`) son solo para Dominio y Privada. Si
Windows marca la red como Pública (pasó en el PC personal el 2026-10-15), el descubrimiento y la
conexión por WiFi fallan sin error en el host. El script avisa solo al instalar.

**Solución:** al arrancar y cuando cambia la red (`NetworkChange.NetworkAddressChanged`), consultar
el perfil (`INetworkListManager` o WMI `MSFT_NetConnectionProfile`). Si es Público, mostrar en el
menú "La red WiFi es Pública: la tablet no podrá conectarse por WiFi" con un enlace a la
configuración de red. Por USB no afecta.

### R7. Archivos de estado escritos sin atomicidad — Baja, S ✅

*Hecho en 0.8.1:* `SafeFile.WriteAllText` (temporal + `File.Replace`) y `SafeFile.Quarantine`
(`.bad`) en `settings.json`, `paired-devices.json` y `host-state.json`.

**Qué pasa:** `settings.json`, `paired-devices.json` y `host-state.json` se escriben con
`File.WriteAllText`. Un corte de luz o un cierre forzado a mitad del guardado deja JSON truncado; al
leerlo se usan valores por defecto en silencio. En `paired-devices.json` eso significa que todas las
tablets tienen que volver a emparejarse.

**Solución:** escribir a `*.tmp` y `File.Replace` (o `File.Move` con sobrescritura). Si la lectura
falla, renombrar el archivo a `*.bad` (no pisarlo con el próximo guardado) y registrarlo.

### R8. Monitor virtual huérfano si el host se cierra a la fuerza — Baja, S ✅

*Vigilante (0.8.2):* `VirtualDisplayWatchdog`. La bandeja lanza `nexscreen-host.exe --watchdog <pid>`
(o ella misma si no está) al conectarse un dispositivo; espera a que muera y quita el monitor
(salvo que haya otra bandeja en marcha). Probado matando la bandeja a la fuerza y por nombre.
Sigue sin cubrir un corte de luz o pantalla azul (se limpia al abrir NexScreen). Pendiente de
verificar: si el driver deja el monitor puesto tras reiniciar, antes de que NexScreen abra.

#### Nota de la 0.8.1 (parcial)

*Hecho en 0.8.1:* `VirtualDisplay.RegisterEmergencyCleanup` quita el monitor en `ProcessExit` y en
`UnhandledException` (bandeja y consola). Sin probar en vivo; un `kill` sigue sin cubrirse.

**Qué pasa:** si NexScreen se cae o se mata con una sesión extendida, el monitor virtual queda en
el escritorio sin tablet: las ventanas que estaban ahí quedan en una pantalla invisible hasta el
próximo arranque (`HostStartup.Prepare` lo quita).

**Solución:** quitarlo también en `AppDomain.UnhandledException` y al cerrar la sesión de Windows.
No cubre un `kill`; para eso, documentar Win+P → "Solo pantalla del PC".

## Prioridad alta

### 1. Seguridad de la conexión por WiFi — ✅ hecho

TLS + emparejamiento por PIN, protocolo v2 (ver CLAUDE.md, "Seguridad por WiFi", y
docs/protocol.md). Queda abierto: un PAKE (SPAKE2) para que ni siquiera un man-in-the-middle
activo durante el emparejamiento pueda probar los PINs fuera de línea.

<details><summary>Notas originales</summary>

### Seguridad de la conexión por WiFi — M

**Qué:** hoy cualquier dispositivo de la red puede conectarse al puerto 27190, ver la pantalla e
inyectar toques. Agregar emparejamiento y cifrado.

**Cómo:**
- Emparejamiento con un PIN de 6 dígitos que muestra la bandeja la primera vez; la tablet lo
  ingresa y ambos guardan una clave compartida (o el certificado del otro).
- TLS sobre el socket (`SslStream` en el host, `SSLSocket` en Android) con certificado
  autofirmado fijado tras el emparejamiento.
- Por USB (`adb reverse`, 127.0.0.1) se puede omitir: el cable ya implica confianza.
- Requiere protocolo v2 (`Wire.Version` = 2): actualizar los cuatro lugares (ver CLAUDE.md).

</details>

### 2. Pedido de keyframe y bitrate adaptativo — ✅ hecho

Mensaje `REQUEST_KEYFRAME` y bitrate AIMD medido por el bloqueo del socket (ver docs/protocol.md y
CLAUDE.md, "Video"). Con ffmpeg ambas cosas se hacen reemplazando la captura en caliente (~350 ms
de arranque, sin cortar la imagen); el pipeline nativo (idea 7) lo haría sin reemplazar nada.

<details><summary>Notas originales</summary>

**Qué:** hoy, si se pierde o corrompe un cuadro, la imagen queda con artefactos hasta el próximo
keyframe (cada 2 s), y el bitrate es fijo aunque el WiFi se congestione.

**Cómo:**
- Mensaje nuevo tablet → host `REQUEST_KEYFRAME` cuando el decoder reporta un error. Con ffmpeg
  como subproceso no se puede forzar un IDR: reiniciar la captura (ya existe ese camino) o, mejor,
  resolverlo con el pipeline nativo (idea 7).
- Medir la cola de envío del socket y el RTT (ya se mide con PING) para bajar o subir el bitrate.
- Ya estaba previsto en docs/protocol.md ("Cambios previstos").

</details>

### 3. Actualización automática de la app de Windows — ✅ hecho

La bandeja busca versiones nuevas en GitHub Releases y las instala con un clic (ver CLAUDE.md,
"Actualización automática"). La app de la tablet ya se actualiza sola al enchufarla.

## Prioridad media

### 4. Licencia del repo y firma del instalador — S

**Licencia: ✅ hecho** (MIT, archivo `LICENSE`).

**Firma: solicitud enviada a SignPath Foundation el 2026-10-15, en espera de respuesta.** Si
aprueban, falta integrar la acción de firma en `release.yml` (ver CLAUDE.md, "Firma del
instalador"). El instalador no está firmado, así que Windows SmartScreen muestra una
advertencia al descargarlo.

**Cómo:** SignPath Foundation firma gratis proyectos open source (la misma que firma el Virtual
Display Driver). Solicitar el alta con el repo y la licencia MIT, e integrarlo en `release.yml`.

### 5. 90 Hz — ✅ hecho (0.6.0)

Generalizado: la app informa la frecuencia en HELLO y el host transmite a 60, 90 o 120 fps (ver
CLAUDE.md, "Ajustes según el dispositivo y la GPU"). Falta medir si Quick Sync y el WiFi sostienen
90 fps en la tablet.

<details><summary>Notas originales</summary>

### 90 Hz — S/M

**Qué:** la Galaxy Tab S9 FE tiene pantalla de 90 Hz; hoy se transmite a 60 fps.

**Cómo:**
- La tablet informa su frecuencia en HELLO (`Display.getRefreshRate()`), campo nuevo opcional.
- El host agrega `2304x1440@90` al XML del driver (`VddSettings.EnsureResolution` ya lo soporta)
  y usa `framerate=90` en ddagrab.
- Verificar que Quick Sync y la red sostengan 90 fps; opción "Fluidez" en la bandeja.

</details>

### 6. Audio del PC en la tablet — M (implementado, falta probarlo en el dispositivo)

**Estado:** el host captura con WASAPI loopback y manda PCM s16le 48 kHz (sin Opus: ~1,5 Mbps no
justifica una dependencia ni latencia de codificación; `AudioConfig.Codec` deja la puerta abierta).
Probado de extremo a extremo con `fake_client.py --audio`. La app (`audio/AudioPlayer.kt`) está
escrita pero **sin compilar ni probar** (este PC no tiene el SDK de Android). Falta: sincronía fina
con el video (hoy se reproduce al llegar) y, si hace falta, Opus.

**Qué:** escuchar el sonido del PC por los parlantes de la tablet (útil para videos).

**Cómo:** captura WASAPI loopback (NAudio o P/Invoke), Opus a 48 kHz, mensaje `AUDIO` con
timestamp; en Android `MediaCodec` (Opus) + `AudioTrack` en modo baja latencia. Opción en la
bandeja (desactivado por defecto). Cuidar la sincronía con el video.

### 7. Pipeline de captura nativo (sin ffmpeg) — ✅ hecho

Desktop Duplication directo → VideoProcessor (NV12 en la GPU) → NVENC directo o MFT de Media
Foundation, con ffmpeg de respaldo (ver CLAUDE.md, "Pipeline nativo"). Sostiene los fps que pide el
dispositivo (ffmpeg se quedaba en ~72) y atiende keyframe y bitrate sin reemplazar la captura.
Queda abierto: probar AMD, HDR y la sesión bloqueada; el instalador sigue incluyendo ffmpeg (~95 MB)
por el respaldo.

<details><summary>Notas originales</summary>

**Qué:** reemplazar el subproceso ffmpeg por captura y codificación dentro del host.

**Por qué:** menos latencia (sin pipe ni FLV), keyframes a pedido, bitrate dinámico, y el
instalador baja de ~95 MB a ~30 MB.

**Cómo:** Windows.Graphics.Capture o DXGI Desktop Duplication con Vortice, conversión a NV12 en
GPU (VideoProcessor de D3D11) y codificación con Media Foundation (MFT de hardware de Intel).
Implementar `IVideoSource` (la interfaz ya existe) y dejar ffmpeg como respaldo.

</details>

### 8. Varias tablets a la vez — L

**Qué:** usar dos o más tablets como monitores simultáneos.

**Cómo:**
- El driver admite varios monitores (`<count>` en el XML, `SETDISPLAYCOUNT` por el pipe).
- `StreamServer` hoy mantiene una sola sesión (un cliente nuevo reemplaza al anterior): pasar a
  una sesión por tablet, identificada por un id del dispositivo en HELLO.
- Posición y escala guardadas por tablet en `host-state.json`.
- `DisplayConfig` debe asignar cada target virtual a una sesión (hoy asume uno solo).

## Prioridad baja

### 9. HEVC por WiFi — S/M
H.265 usa ~40 % menos ancho de banda a igual calidad. Quick Sync (`hevc_qsv`) y la tablet
(`MediaCodec` "video/hevc") lo soportan. Negociar el codec en HELLO/CONFIG y usarlo por WiFi.

### 10. Modo vertical — S/M
Usar la tablet en vertical (1440×2304) para documentos o código. El driver acepta la resolución
rotada; la app debe permitir rotación y avisar al host para reconfigurar el monitor virtual.

### 11. Atajos en la tablet — M
Barra lateral opcional con atajos (deshacer, copiar/pegar, Win+Tab, teclado en pantalla) y botón
del S Pen configurable. Se envían como teclas con un mensaje `KEY` e `SendInput` en el host.

### 12. Instalar la app por WiFi (adb inalámbrico) — M
Emparejar `adb` por WiFi (Android 11+, `adb pair`) para que la instalación y actualización
automática de la app funcione sin cable.

### 13. Distribución de la app Android — S
Publicar el APK en Google Play o F-Droid para no depender de la depuración USB en la primera
instalación. Requiere política de privacidad y ficha de la app.
