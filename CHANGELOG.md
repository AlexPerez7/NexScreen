# Cambios

Lo nuevo de cada versión de NexScreen. Cada release de GitHub muestra la sección de su versión
(ver `scripts/release-notes.ps1`): **agregar la sección antes de crear el tag**.

## [0.8.2] - sin publicar

### Correcciones

- **Sin pantalla fantasma si NexScreen se cierra a la fuerza.** Cuando conectas un dispositivo,
  NexScreen deja un pequeño vigilante sin ventana. Si NexScreen se cierra de golpe (Administrador
  de tareas, `taskkill`, un cuelgue), el vigilante quita el monitor virtual y tus ventanas vuelven
  a la pantalla principal; antes quedaban en una pantalla invisible hasta volver a abrir NexScreen.
  Un corte de luz o una pantalla azul siguen dejándola hasta el próximo inicio de NexScreen.

## [0.8.1] - 2026-12-11

### Mejoras

- **"Reparar monitor virtual" también reinstala el driver.** Si una actualización de Windows
  lo quita por completo, la bandeja lo avisa (al abrir y al conectar el dispositivo) y puede
  volver a instalarlo con los mismos paquetes verificados del instalador, con tu permiso de
  administrador. Si dices que no al abrir, no vuelve a preguntar; sigue disponible en el menú.
- Con el modo "Extender" elegido y el driver desinstalado, NexScreen ya no se queda sin
  arrancar: abre igual y el dispositivo sale en espejo con un aviso.
- **Aviso de red Pública.** Si Windows marca tu red WiFi como Pública, el firewall de NexScreen no
  la cubre y el dispositivo no puede conectarse por WiFi (por USB sí). Ahora la bandeja lo avisa
  una vez y deja una opción en el menú que abre la configuración de red. Ignora las redes de VPN
  y otros adaptadores virtuales.

### Correcciones

- **Si no se puede extender el escritorio, el dispositivo ya no se reconecta sin parar.** Antes,
  cualquier fallo al agregar el monitor virtual (por ejemplo, justo después de reinstalar el
  driver) cortaba la conexión; el dispositivo reintentaba cada pocos segundos y cada intento
  mostraba un globo "Dispositivo desconectado". Ahora la conexión sigue en espejo, la app lo dice
  en pantalla y la bandeja muestra un solo aviso con el motivo.
- **Avisos sin repetir.** El globo de "Dispositivo desconectado" con el mismo motivo se muestra
  como máximo una vez cada 5 minutos, y "Dispositivo conectado" solo cuando la conexión quedó
  lista.
- **Configuración del monitor virtual dañada o ausente.** Si `vdd_settings.xml` falta, está
  corrupto o no tiene resoluciones, NexScreen lo recrea con la configuración básica (la copia
  dañada queda como `vdd_settings.xml.bad`). Si no puede escribirlo, la sesión sigue en espejo y
  el aviso dice que falta permiso de escritura.
- **Archivos de preferencias a prueba de cortes.** `settings.json`, `paired-devices.json` y
  `host-state.json` se guardan de forma atómica: un corte de luz a mitad del guardado ya no los
  deja truncados. Si uno está dañado, queda como `.bad` en vez de perderse al guardar de nuevo
  (antes un `paired-devices.json` dañado obligaba a emparejar todos los dispositivos otra vez).
- **El monitor virtual se quita también si NexScreen se cierra por un error fatal** o al cerrar
  la sesión de Windows, para que las ventanas no queden en una pantalla invisible.
- **NexScreen ya no deja de abrir si falta ffmpeg** (por ejemplo, si un antivirus lo pone en
  cuarentena). Arranca con el encoder propio, que no lo necesita, y solo falla la conexión si ese
  tampoco puede, con un mensaje que dice qué falta.
- Si el driver tenía la configuración vieja (la resolución del dispositivo estaba en
  `vdd_settings.xml` pero el driver no la ofrecía), NexScreen ahora lo recarga solo en vez de
  fallar.
- La app del dispositivo espera cada vez más entre reintentos (1,5 s hasta 10 s) y solo cuenta la
  conexión como buena cuando llega video; así deja de insistir si algo falla siempre. Requiere la
  app 0.8.1 en el dispositivo.

## [0.8.0] - 2026-11-20

### Novedades

- **La app de Android también busca actualizaciones.** En la pantalla principal, el botón
  "Buscar actualizaciones" consulta GitHub, descarga la versión nueva y la instala (Android pide
  permitir la instalación desde NexScreen la primera vez). Solo se conecta a internet cuando tú lo
  pides. Conectar el dispositivo por USB sigue actualizando la app solo, como hasta ahora.
- **El monitor virtual se repara con tu permiso.** Si el driver se cae (por ejemplo, tras
  actualizar Windows), la bandeja lo avisa y pregunta una vez si quieres repararlo; también está
  la opción "Reparar monitor virtual" en su menú. Pide permiso de administrador y nunca lo hace sin
  confirmar.

### Novedades

- **Audio del PC en el dispositivo** (opcional). Activa "Enviar el audio del PC al dispositivo" en
  el menú de la bandeja y lo que suena en el PC sale por los parlantes de la tablet o el celular.
  Hace falta actualizar la app del dispositivo.

### Mejoras

- **El monitor virtual se comprueba en cada conexión.** Antes, si el driver estaba caído al abrir
  NexScreen, el modo "espejo" se quedaba fijo aunque el driver volviera a funcionar y había que
  reiniciar la bandeja. Ahora se reevalúa al conectar el dispositivo.
- Si el dispositivo sale en espejo porque el monitor virtual no está disponible, la app lo dice en
  pantalla ("El monitor virtual no está funcionando: se está espejando la pantalla principal…").
  Requiere la app 0.8.0 en el dispositivo; con una anterior el aviso solo sale en el PC.
- **Privacidad y transparencia.** El instalador muestra antes de instalar qué cambia en el
  sistema (monitor virtual, firewall, inicio con Windows) y qué datos usa NexScreen. Hay una
  [política de privacidad](PRIVACY.md): la única conexión a internet es la búsqueda de
  actualizaciones en GitHub.
- Nueva opción en el menú de la bandeja, "Buscar actualizaciones automáticamente", para
  desactivar esa conexión sin editar archivos.
- El proyecto tiene licencia MIT.

## [0.7.0] - 2026-10-15

### Novedades

- **Más fluidez: los 90 y 120 fps del dispositivo, de verdad.** NexScreen captura y codifica el
  video por su cuenta, sin ffmpeg, y sostiene la frecuencia de la pantalla del dispositivo (90 fps
  estables con la Galaxy Tab S9 FE por USB; antes se quedaba en ~70 aunque la pantalla pidiera 90).
  Funciona con NVIDIA (NVENC) e Intel (Quick Sync); si algo no está disponible, sigue con ffmpeg como
  hasta ahora.

### Mejoras

- El keyframe que pide el dispositivo y los cambios de bitrate por la red se aplican al instante,
  sin reiniciar la captura.
- Con el escritorio quieto, la bandeja muestra menos fps (ya no se repiten cuadros iguales).

## [0.6.0] - 2026-10-15

### Novedades

- **Funciona con más equipos.** Además de Intel Quick Sync, NexScreen codifica el video con
  **NVIDIA (NVENC)** y **AMD (AMF)**, y elige solo el de la GPU a la que está conectada la pantalla
  (también en PCs con dos GPU). Si ninguno funciona prueba Media Foundation por GPU y, al final, por CPU.
- **Celulares además de tablets.** El video ya no queda debajo de la cámara (perforación o muesca):
  el monitor se crea con el área libre de la pantalla.
- **Hasta 120 fps.** Se transmite a la frecuencia de la pantalla del dispositivo (60, 90 o 120 Hz)
  y la app le pide a Android que la use. Con un encoder por CPU se queda en 60 fps.
- **Escala automática.** La escala de Windows se elige según la densidad de la pantalla
  (150 % en una tablet de 11", más en un celular). Es la opción nueva por defecto de "Escala";
  si ya tenías una elegida, se mantiene.
- **Bitrate adaptativo.** Si el WiFi no da abasto, NexScreen baja la calidad del video en vez de
  acumular atraso, y la vuelve a subir de a poco cuando la red se recupera. La calidad elegida en
  la bandeja ("Alta", "Normal", "Ahorro") es ahora el máximo. Mientras está reducida, la bandeja
  lo indica ("red lenta").

### Mejoras

- La calidad ("Alta", "Normal", "Ahorro") se ajusta a la resolución y los fps del dispositivo: un
  celular de 120 Hz recibe más bitrate que una tablet de 60 Hz con la misma opción.
- Si la tablet tiene un error al decodificar el video, se recupera sola en menos de un segundo
  (le pide al PC una imagen completa) en vez de cortar la conexión.
- Los reinicios de la captura (por ejemplo, al reordenar las pantallas) ya no reinician el
  decoder de la tablet cuando no cambió la configuración del video.

## [0.5.0] - 2026-10-14

### Novedades

- **Actualización automática del PC.** La bandeja busca versiones nuevas al iniciar y una vez por
  día, te avisa con una notificación y la instala con un clic (pide permiso de administrador y
  vuelve a abrirse sola). También puedes buscar a mano con "Buscar actualizaciones" en el menú.
- **Conexión por WiFi cifrada y con emparejamiento.** Todo el tráfico por WiFi va cifrado (TLS).
  La primera vez que una tablet se conecta, el PC muestra un código de 6 dígitos que hay que
  ingresar en la tablet; después se conecta sola. Por USB no cambia nada.
- Menú "Tablets emparejadas (WiFi)" en la bandeja para olvidar una tablet.

### Mejoras

- Un equipo de la red que no está emparejado ya no puede cortar la conexión de tu tablet.
- El instalador cierra el servicio de adb de NexScreen antes de actualizar (antes podía fallar
  con el archivo en uso).

### Importante

- Protocolo v2: la app de la tablet tiene que ser la 0.5.0. Se actualiza sola al enchufarla por
  USB con NexScreen abierto en el PC.
- Si vienes de la 0.4.0, esta versión se instala a mano (la 0.4.0 no tiene el actualizador).
- Al actualizar, la tablet tiene que emparejarse una vez para usar WiFi.

## [0.4.0] - 2026-10-14

Primera versión publicada.

- Usa una tablet Android como monitor extendido (o espejo) del PC, por USB o WiFi.
- Táctil y S Pen con presión hacia Windows.
- App de bandeja: modo, posición, calidad y escala de la tablet; inicia con Windows.
- Autoconexión por USB: al enchufar la tablet le instala la app, la abre y se conecta.
- Descubrimiento del PC por WiFi desde la tablet.
- Instalador para Windows con el monitor virtual y las reglas del firewall.
