<div align="center">

<img src="assets/vinyl-256.png" width="128" alt="Vinyl Ripper" />

# Vinyl Ripper

**Convierte tu colección de Discogs en MP3 con un par de clics.**

Elige una de tus listas de Discogs (colección, deseados, inventario, listas personalizadas) o añade cualquier sello o lista pública por su URL, marca los discos que quieras, y Vinyl Ripper baja cada pista desde YouTube con [yt-dlp](https://github.com/yt-dlp/yt-dlp) y la convierte a MP3, todo en una interfaz de escritorio en modo oscuro.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![WPF](https://img.shields.io/badge/UI-WPF-0078D4?logo=windows&logoColor=white)
![Tests](https://img.shields.io/badge/tests-xUnit-5FB832)
![Dark mode](https://img.shields.io/badge/theme-dark%20only-1B1B1F)
![License](https://img.shields.io/badge/license-MIT-yellow)

</div>

---

## ✨ Características

| | |
|---|---|
| 🔐 **Token cifrado** | El token personal de Discogs se guarda cifrado con **AES-256-GCM** (clave derivada con PBKDF2 a partir de la identidad de máquina + usuario). Nunca toca el disco en claro. |
| 🗂 **Tres niveles** | Árbol de fuentes (Colección → carpetas, Deseados, Inventario, Listas → listas, Sellos → sellos) → discos → pistas. |
| 🏢 **Sellos y listas por URL** | Con el **＋** de *Sellos* o de *Listas* se pega la URL de un sello (`discogs.com/es/label/2971-Time-Unlimited`) o de cualquier lista pública (`discogs.com/es/lists/…/23026`) y se cargan todos sus discos, página a página. Si una lista contiene sellos o artistas, se cargan también todos sus discos (de los artistas, los suyos propios, no los recopilatorios en los que salen). Lo añadido se quita con **✕**, y con ello todo lo que se guardó de él (salvo lo que siga usando otra fuente). |
| 📅 **Años de las listas** | La API de listas no da el año de cada disco. Al añadir una lista, o con su botón **📅**, se buscan en segundo plano tras confirmar cuántos discos son y cuánto tardará (≈ 1 s por disco: 300 discos, unos 5 minutos). Se van viendo según llegan y se guardan; los discos ya consultados alguna vez (al abrirlos, añadirlos o descargarlos) dan su año sin preguntar a Discogs. |
| 🔎 **Filtrar y ordenar** | Texto (artista, título, formato), años **Desde** / **Hasta** (incluidos) y orden por año o por nombre en los dos sentidos. |
| ✅ **Selección acumulativa** | Marca discos completos o pistas sueltas con Ctrl / Shift + clic, pásalos a *Seleccionados* (agrupados por disco) y sigue añadiendo desde otras carpetas o listas. **Añadir sólo A1** pasa sólo el primer corte de la cara A de cada disco marcado. |
| 🎧 **Escuchar antes de bajar** | Cada pista (en *Pistas* y en *Seleccionados*) tiene un ▶ que pasa a ■ mientras suena. Un spinner indica que se está preparando (unos segundos la primera vez). Abajo aparece una barra de progreso: pincha o arrastra para saltar a cualquier punto. Suena exactamente lo que se descargaría. |
| 🎵 **Vídeos de Discogs primero** | Si la edición tiene vídeos de YouTube asociados en Discogs se usan esos; si no, se busca `artista + pista` y se baja el primer resultado que no sea un directo (una radio 24 h de YouTube no acabaría nunca) ni dure más de 15 minutos (un «5 horas de fuegos artificiales» no es la canción): se pasa al siguiente. Los vídeos de Discogs y las URL pegadas a mano no tienen límite de duración. |
| 📦 **Herramientas con un clic** | En ⚙ → *Herramientas* se ve si están yt-dlp, ffmpeg y deno, y **Instalar lo que falta** los descarga a `Documentos/vinyl-ripper/tools`, sin instaladores ni permisos de administrador (ffmpeg, la compilación que recomienda yt-dlp; deno, con el que yt-dlp resuelve los retos de YouTube). Si falta yt-dlp, además, se descarga solo al usarlo. |
| 🔄 **yt-dlp al día** | Mientras se ve la pantalla de inicio se comprueba si hay una versión nueva de yt-dlp (YouTube cambia a menudo y las viejas dejan de funcionar); si la hay, se pregunta y se descarga en segundo plano. |
| 🧹 **Sin basura** | Los intermedios de yt-dlp (`.webm`, `.part`…) y las pistas escuchadas van a `Documentos/vinyl-ripper/temp`, que se vacía al abrir y al cerrar la app, incluso si se cierra de golpe (un pequeño vigilante espera a que termine y limpia). En la carpeta del disco sólo aparecen MP3. |
| 🔁 **Reintentos** | Un fallo de Discogs o YouTube (un error 500, un corte) no para nada. Discogs se reintenta solo. Las pistas o discos que fallen se reintentan una vez al final. Una pista que tarde más de 5 minutos se salta (no se reintenta sola). Lo que siga fallando se avisa todo junto, en un solo mensaje, con un botón **Reintentar**. La barra cuenta las fallidas sobre la marcha. Si YouTube bloquea («confirma que no eres un bot», 429) 5 pistas seguidas, la descarga hace una pausa de 2 minutos con cuenta atrás; si al volver sigue bloqueando, se para y avisa en ese momento. Con la sesión de YouTube guardada la descarga ya va con tu cuenta de YouTube y esto casi no pasa; sin ella, el aviso ofrece **Seguir con mi sesión** para importarla. Si no, las que faltan se bajan luego con **Reintentar** o **Continuar**. La escucha previa también espera y reintenta sola si YouTube la frena. |
| 🖼 **Etiquetas de Discogs en cada MP3** | Tras generar cada MP3 se le escriben, con ffmpeg y sin recodificar el audio, etiquetas **ID3v2.3** sacadas de Discogs y no del vídeo: título, artista, álbum, artista del álbum, año, número de pista, sello, número de catálogo, estilos (como género) y la portada del disco. Si un disco no tiene portada, el resumen final lo indica. |
| 🩹 **URL manual** | Tras una descarga, las pistas que salieron de otra fuente se marcan en amarillo y las que no salieron, en rojo. Con doble clic se pega la URL de donde bajarla (YouTube, SoundCloud, Bandcamp… lo que sepa bajar yt-dlp; varias, una por línea, se prueban por orden) y se guarda con la misma carpeta y nombre. Si la fuente pide iniciar sesión, se ofrece usar la sesión de tu navegador. |
| 🏷 **Nombres limpios** | Cada MP3 se llama `Artista - Canción`, sin numerar. Si varios cortes comparten título se distinguen por su posición en el vinilo (`Artista - Anonim A1`, `Artista - Anonim A2`…). |
| ⚡ **Discogs sólo una vez** | El detalle de cada disco (tracklist, vídeos, portada, sello y estilos), los discos de cada sello y artista y la composición de cada lista se guardan en `Documentos/vinyl-ripper/cache` y no se vuelven a pedir a la API, ni en siguientes arranques: un sello o una lista se abre al instante la segunda vez. Añadir un disco que ya está entero en *Seleccionados* ni siquiera lo consulta. **↻** vuelve a pedir la fuente abierta y sus sellos y artistas; **Vaciar caché** en ⚙ lo olvida todo. |
| 📊 **Progreso real** | Spinner para lo indeterminado y barra de progreso global con el **tiempo estimado** que falta y las pistas que se están bajando. |
| 🔑 **Sesión de YouTube** | Brave, Chrome y Edge cifran sus cookies de forma que yt-dlp no sabe leer, así que la sesión se exporta a un `cookies.txt` con la extensión «Get cookies.txt LOCALLY», desde una ventana privada que se cierra enseguida (si no, el navegador renueva las cookies y dejan de valer en minutos), y se importa en ⚙ → **Sesión de YouTube** (o desde el aviso, si YouTube bloquea y aún no hay ninguna). Al importarlo, la app comprueba que tenga la sesión de YouTube iniciada, lo guarda **cifrado con DPAPI de Windows** (sólo tu usuario de Windows en este equipo puede descifrarlo) en `youtube-session.bin` y **borra el archivo original**. Con la sesión guardada, descargas y escucha previa van **siempre** con ella, sin preguntar. En claro sólo existe en memoria y en un archivo temporal propio de cada yt-dlp, que se borra al acabar. **Quitar** la olvida. |
| ⏩ **3 a la vez** | Se bajan 3 pistas en paralelo: unas tres veces más rápido, sin llegar a lo que haría que YouTube empezase a bloquear. |
| 🚀 **Pantalla de inicio** | Lo primero que se ve al abrir la app, al menos 3 segundos y hasta que la ventana principal está lista. La misma imagen ilustra el instalador y el desinstalador. |
| 💾 **Todo se recuerda** | Lista elegida, filtros, orden, discos seleccionados, sellos y listas añadidos, tamaño y posición de ventana… se guardan a cada cambio. |
| 🌙 **Modo oscuro de verdad** | Desplegables, listas, hovers, scrollbars, tooltips, diálogos y hasta la barra de título nativa. |
| ❌ **Sin botones de cerrar** | Ventanas y diálogos se cierran con la X. Sin confirmación al salir. |

## 🖼️ Cómo se usa

```
┌────────────────────────────────────────────────────────────────────────────────────┐
│ 🎧 Vinyl Ripper              Desde [1995] Hasta [1998] [ Filtrar discos…      ] ⚙  │
├──────────────────┬─────────────────────────────────┬───────────────────────────────┤
│ Fuente        ↻  │ Discos (48)  [Año: más reciente]│ Seleccionados (11 pistas)     │
│ ▾ 📚 Colección   │ ▪ Pink Floyd – Animals    1977  │ Pink Floyd – Animals · 2      │
│    🗂 Todo   312 │ ▪ Pink Floyd – Meddle     1971  │   A2  Dogs             17:06  │
│    📁 Rock    48 │ ▪ Radiohead – Kid A       2000  │   B2  Sheep            10:20  │
│    📁 Jazz    27 │        [Añadir discos completos ➜] │ Nirvana – Nevermind · 9    │
│  ♥ Deseados      ├─────────────────────────────────┤   01  Smells Like…      5:01  │
│  🏷 Inventario   │ Pistas · Pink Floyd – Animals   │   …                           │
│ ▾ 📝 Listas    ＋│ A1 Pigs On The Wing (Part One)  │                               │
│    📄 Para el DJ │ A2 Dogs                  17:06  │                               │
│ ▾ 💿 Sellos    ＋│ B1 Pigs (Three Different Ones)  │                               │
│    🏢 Harvest ✕  │                                 │                               │
│                  │            [Añadir pistas ➜]    │        [⬅ Quitar] [Vaciar]    │
├──────────────────┴─────────────────────────────────┴───────────────────────────────┤
│ [⬇ Descargar MP3] [📂 Abrir carpeta de salida]          ◌ Descargando 7/11 · Dogs… │
│ ██████████████████████████████████░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░░ │
└────────────────────────────────────────────────────────────────────────────────────┘
```

1. Pulsa **⚙** y pega tu token de Discogs (*discogs.com → Settings → Developers → Generate new token*). Puedes comprobarlo con **Probar**.
2. En **Fuente** elige una carpeta de la colección, deseados, inventario o una lista; los discos se cargan con progreso por páginas. Con **＋** en *Sellos* o *Listas* añades un sello o una lista pública pegando su URL de Discogs.
3. Filtra por texto o por años y ordena por año o por nombre. Marca discos y pulsa **Añadir discos completos ➜** (o **Añadir sólo A1 ➜** para quedarte con el primer corte de cada uno), o marca uno para ver sus **Pistas** y añade sólo las que quieras con **Añadir pistas ➜** (o con doble clic). Cambia de carpeta o lista y sigue acumulando.
4. ¿No sabes si es la versión buena? Pulsa **▶** en cualquier pista, en *Pistas* o en *Seleccionados*, para escucharla. Pincha en la barra de abajo para saltar a otro punto y **■** para parar.
5. **⬇ Descargar MP3**. Cada descarga va a su propia carpeta numerada. Si la carpeta de la última descarga ya tiene parte de las pistas seleccionadas (se cortó por un reinicio de Windows, por cerrar la app…), se ofrece **Continuar** ahí bajando sólo las que faltan o empezar en una **Carpeta nueva**. Cada carpeta apunta en `vinyl-ripper-fallidas.json`, pista a pista y al momento, las que fallan y por qué: al continuar, las que fallaron por algo que no cambia (no están en YouTube, el vídeo es demasiado largo o no está disponible) **no se vuelven a intentar** —el aviso dice cuántas se saltan, salen en rojo con su motivo y **Reintentar** las prueba también—, y las que fallaron por algo pasajero (YouTube bloqueando, la red, la app cerrada) sí. Si sólo faltan de las que ya fallaron, el aviso ofrece **Reintentar**las. Las ediciones distintas de un mismo disco (CD, casete, reedición…) comparten carpeta y nombres, así que cada MP3 se baja una sola vez. Abajo se ve cuántas van, cuánto falta y qué pistas se están bajando. **Cancelar** pide confirmación antes de parar.
6. **📂 Abrir carpeta de salida** abre la última carpeta creada en el Explorador.
7. ¿Alguna pista salió en amarillo o en rojo? Doble clic sobre ella en *Seleccionados* y pega la URL de donde bajarla.

### 📁 Dónde acaba todo

```
Documentos/
└── vinyl-ripper/
    ├── settings.json                  ← configuración (token cifrado incluido)
    ├── labels.json                    ← sellos añadidos por URL
    ├── lists.json                     ← listas públicas añadidas por URL
    ├── tools/                         ← yt-dlp.exe, ffmpeg.exe, ffprobe.exe y deno.exe, si no los tenías instalados
    ├── cache/
    │   ├── releases/                  ← detalle de cada disco ya consultado en Discogs (un .json por disco)
    │   └── sources/                   ← discos de cada sello y artista y composición de cada lista (label-/artist-/list-{id}.json)
    ├── temp/                          ← intermedios de yt-dlp y pistas escuchadas (previews/); se vacía al abrir y al cerrar, aunque sea de golpe
    └── 639012345678901234/            ← una carpeta por descarga (DateTime.Ticks, siempre creciente)
        └── Pink Floyd - Animals (1977)/
            ├── Pink Floyd - Pigs On The Wing (Part One).mp3
            ├── Pink Floyd - Dogs.mp3
            └── …
```

Las dos cachés se vacían desde ⚙; al quitar un sello o una lista se borra lo suyo.

Cada MP3 se llama `Artista - Canción` (las etiquetas ID3 llevan aparte los datos completos de Discogs). El artista es el de la pista si Discogs lo indica (recopilatorios, colaboraciones) y, si no, el del disco; en un recopilatorio («Various») sin artista por pista queda sólo la canción. Si varias pistas del disco comparten título (cortes sin nombre, «Anonim», «Untitled»…), se distinguen con su posición en el vinilo: `Artista - Anonim A1.mp3`, `Artista - Anonim A2.mp3`, `Artista - Anonim B1.mp3`.

La carpeta raíz de salida y la calidad MP3 se cambian en ⚙.

## 🧰 Requisitos

- **Windows 10 20H1+ / Windows 11** (barra de título oscura vía DWM).
- **[.NET 10 SDK](https://dotnet.microsoft.com/download)** sólo para compilar (el instalador ya lleva el runtime).
- **yt-dlp**, **ffmpeg** y **deno**: si no están en el sistema, ⚙ → *Herramientas* → **Instalar lo que falta** los descarga.
- Al lanzar yt-dlp se le quitan del `PATH` las carpetas que son enlaces (junctions): Windows no le deja atravesarlas («punto de montaje no confiable», WinError 448) y fallaría en todas las pistas.

## 📦 Instalar

Descarga `VinylRipper-Setup-<versión>-win-x64.exe` de [Releases](https://github.com/xilonoide/vinyl-ripper/releases) y ejecútalo. El instalador:

- se instala **sólo para tu usuario** (`%LocalAppData%\Programs\Vinyl Ripper`), sin pedir permisos de administrador;
- es **autocontenido**: no necesitas tener .NET instalado;
- crea el acceso en el menú Inicio (y en el escritorio si lo marcas) y un atajo a la carpeta de descargas;
- avisa al terminar si no encuentra `ffmpeg` en el `PATH` (la app puede descargarlo desde ⚙);
- al **desinstalar** pregunta si quieres borrar también `Documentos\vinyl-ripper` (configuración, yt-dlp y todos los MP3). Por defecto, no.

## 🚀 Compilar y ejecutar

```powershell
git clone https://github.com/xilonoide/vinyl-ripper.git
cd vinyl-ripper
dotnet build
dotnet run --project src/VinylRipper.Windows
```

### Generar el instalador

Requiere [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`; vale instalado por usuario o por máquina).

```powershell
pwsh installer/VinylRipper.Windows.Installer/build-installer.ps1
```

El script lee la versión del csproj, hace `dotnet publish` (win-x64, self-contained, ReadyToRun) y compila `VinylRipper.Windows.Installer.iss`. El `Setup.exe` queda en `installer/VinylRipper.Windows.Installer/output/`. Para subir versión, cambia `<Version>` en `src/VinylRipper.Windows/VinylRipper.Windows.csproj`.

Las imágenes del asistente (instalador y desinstalador) y la pantalla de inicio salen de `assets/splash.jpg`. Si cambias esa imagen, regenera todo con:

```powershell
pwsh assets/make-splash.ps1
```

## 🧪 Tests

```powershell
dotnet test
```

Cubren el cifrado (ida y vuelta, manipulación, clave distinta), el almacén de configuración (guardado atómico, archivo corrupto, reintento si el antivirus lo tiene abierto), la caché de discos (sobrevive a reinicios, una sola llamada aunque se pida a la vez, reintento tras un fallo, archivos rotos o de otra versión), el cliente Discogs contra un `HttpMessageHandler` falso (cabeceras, paginación, 401, reintento en 429 y en errores 5xx, parseo de tracklists, sellos y listas con sus sellos y artistas, sin repetidos, sello, catálogo y estilos), las URLs de sellos y listas, la caché de sellos, artistas y listas (lo guardado no se vuelve a pedir, ↻ sí, al quitar una fuente se conserva lo que comparte con otras, años buscados que sobreviven a ↻), el filtro y el orden por año y nombre, el primer corte de la cara A, la estimación del tiempo de búsqueda de años, el ripeo con un descargador falso (nunca más de 3 pistas a la vez, progreso de las que están en marcha, reintento automático al final, fallos que se devuelven juntos y se pueden reintentar, nombres que no cambian al reintentar, pistas que se saltan al pasar de 5 minutos, pausa y parada cuando YouTube bloquea varias seguidas, fallidas en el progreso, continuar una descarga cortada sin volver a bajar lo que ya está ni volver a intentar lo que falló por algo que no cambia (sí lo pasajero, y todo con «Reintentar»), un solo MP3 para las ediciones de un mismo disco y, con ffmpeg, que la portada no se borra hasta que todas las pistas del disco la llevan en su ID3), el tiempo estimado, el emparejado pista ↔ vídeo, los argumentos y el parser de progreso de yt-dlp (rutas `home`/`temp`, sin directos, búsquedas que miran varios resultados y saltan los vídeos de más de 15 minutos), los nombres de archivo (`Artista - Canción`, recopilatorios, saneado, títulos repetidos por posición del vinilo), la escucha previa (argumentos de yt-dlp en m4a, caché de pistas escuchadas, reintento si YouTube la frena, formato de tiempos), la limpieza de `temp` y su vigilante (espera al proceso, PID reutilizado), las carpetas numeradas y la portada (elección de la imagen principal, descarga sin token y, si hay ffmpeg en el `PATH`, incrustación real en ID3v2.3 de la portada y de las etiquetas de Discogs, sin dejar las del vídeo), las sesiones de navegador para yt-dlp, la sesión de YouTube (formato del cookies.txt, sesión iniciada, guardada cifrada borrando el original, inservible con otra clave, cookies renovadas por el navegador, archivo temporal propio por proceso que se borra), las URLs manuales, el PATH sin enlaces y la comparación de versiones de yt-dlp.

## 🏗️ Arquitectura

```
vinyl-ripper/
├── src/
│   ├── VinylRipper/            🧠 Core multiplataforma (net10.0, sin dependencias de UI)
│   │   ├── Configuration/      AppPaths · AppSettings · SettingsStore · JsonFileStore · TempJanitor (vacía temp al terminar la app)
│   │   ├── Security/           TokenProtector (AES-256-GCM + PBKDF2) · ISecretProtector (DPAPI en Windows)
│   │   ├── Discogs/            DiscogsClient · ReleaseDetailsCache · SourceCache (sellos, artistas, listas) · DiscogsUrl · YearFilter · ReleaseOrder · SideA · modelos
│   │   ├── YouTube/            ToolLocator · ToolInstaller (yt-dlp, ffmpeg, deno) · YtDlpUpdates · YtDlpDownloader (IAudioDownloader) · SearchPath · BrowserSessions · YouTubeCookies · YouTubeCookieStore (sesión cifrada) · SourceUrl · parser de progreso
│   │   ├── Ripping/            RipService (3 a la vez, reintentos) · ThrottleGuard (pausa y parada si YouTube bloquea) · FailedTracksLog (fallidas de cada carpeta) · RipEta · RipLog · CoverArtEmbedder (portada y etiquetas) · Mp3Tags · TrackMatcher · OutputFolders · FileNameSanitizer
│   │   └── Preview/            TrackPreviewService (pista en m4a para escucharla) · PreviewTime
│   └── VinylRipper.Windows/    🪟 WPF (net10.0-windows), MVVM con CommunityToolkit.Mvvm
│       ├── Program.cs          Main propio: arranca la app o, con un argumento, sólo el vigilante de temp
│       ├── Themes/Dark.xaml    Tema oscuro completo (TreeView, ListBox, ComboBox, ScrollBar, ProgressBar…)
│       ├── Controls/           Spinner · DarkTitleBar · converters
│       ├── Dialogs/            DarkMessageBox · SettingsWindow · AddSourceDialog · ManualUrlDialog · CookiesFilePicker
│       └── ViewModels/         MainViewModel (+ .Years: búsqueda de años, + .Updates: actualizar yt-dlp) · PreviewPlayer (NAudio) · SourceNode · SettingsViewModel
├── tests/
│   └── VinylRipper.Tests/      🧪 xUnit sobre el core
├── installer/
│   └── VinylRipper.Windows.Installer/
│       ├── VinylRipper.Windows.Installer.iss   📦 script Inno Setup (por usuario, bilingüe es/en)
│       └── build-installer.ps1                 publish + ISCC → output/VinylRipper-Setup-<ver>-win-x64.exe
└── assets/
    ├── make-icon.ps1           🎨 genera Assets/vinyl.ico (9 tamaños) y vinyl-256.png
    └── make-splash.ps1         🚀 desde splash.jpg: pantalla de inicio e imágenes del instalador (images/)
```

El core no sabe nada de WPF: un futuro `VinylRipper.Linux` (Avalonia, GTK, CLI…) sólo tiene que aportar la UI y, si quiere, su propio `IKeyMaterialProvider`.

## ⚖️ Aviso

Vinyl Ripper es una herramienta personal para escuchar en digital los discos que ya tienes. Respeta los términos de servicio de YouTube y Discogs y los derechos de los artistas.

## 📄 Licencia

[MIT](LICENSE)
