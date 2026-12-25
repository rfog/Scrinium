# Scrinium

Gestor personal de documentos en el que **tus ficheros siguen siendo ficheros normales** en tus carpetas. Añade una forma
rápida de recibirlos, buscarlos, archivarlos y trabajar con ellos. Hay aplicación para Windows y para macOS, un servidor
con página web para el móvil y una interfaz para Linux (KDE). Todo está en español.

Es la continuación de [Anaquel](https://github.com/rfog/Anaquel), y por eso parte del código conserva ese nombre.

> **Proyecto personal en uso.** Lo hago para mis equipos y lo publico por si le sirve a alguien. No hay paquetes ya
> compilados ni garantía de que se atiendan incidencias o propuestas.

## Qué hace

- **Inbox y bases**: lo nuevo cae en una bandeja de entrada y se archiva en carpetas normales, con sugerencias según los documentos parecidos.
- **Búsqueda por contenido** con índices propios (Lucene.NET): PDF, Office, ePub, HTML, Markdown y texto.
- **PDF**: anotar, OCR, girar, extraer, unir y ordenar páginas, y traducir conservando el formato.
- **IA opcional**, local (LM Studio o compatible con OpenAI) o en la nube (Gemini, Claude): resumir, traducir y preguntar a tus documentos.
- **Proyectos**: reúne lo que tienes en tus bases sobre lo que estás escribiendo.
- **Audio**: limpieza de ruido, transcripción con Whisper y resumen.
- **Scrinium Server**: buscar y ordenar desde el móvil, lector de RSS y podcasts.
- **Pedefinator**: programa aparte, para Windows y macOS, que convierte escaneados en PDF con texto, mucho más pequeños, o en ePub.
- Reglas automáticas, duplicados, verificación de ficheros, carpetas emparejadas y extensión para Edge y Chrome.

| Manual | |
| --- | --- |
| [Scrinium](docs/MANUAL.md) | Windows, la web y el móvil |
| [Scrinium para macOS](Mac/docs/MANUAL.md) | Lo propio del Mac |
| [Pedefinator](docs/MANUAL-OCR.md) | Escaneados a PDF y ePub |
| [Scrinium Server](docs/SERVIDOR.md) | Notas técnicas del servidor |

## Compilar

Hace falta el SDK de .NET 10.

**Windows** (10 22H2 u 11, con el runtime de WebView2):

```
dotnet build Anaquel.sln
dotnet run --project src/Anaquel.App
dotnet run --project src/Scrinium.Ocr.App
```

**macOS** (15 o posterior): véase [Mac/README.md](Mac/README.md).

**Linux** (KDE Plasma 6; la interfaz va por detrás de las otras dos): véase [Linux/README.md](Linux/README.md).

**Servidor**: `dotnet run --project src/Scrinium.Server -- --data CARPETA run`. Se usa en Windows, como servicio; en Linux y en
contenedor compila, pero no está probado.

### En Windows

- La configuración, los índices y el registro se guardan en `%LOCALAPPDATA%\Scrinium`. Para probar sin tocar tus datos,
  define `SCRINIUM_DATA` y `SCRINIUM_INBOX` con otras carpetas.
- La transcripción necesita el runtime de Visual C++ 14.40 o posterior
  ([x64](https://aka.ms/vs/17/release/vc_redist.x64.exe), [ARM64](https://aka.ms/vs/17/release/vc_redist.arm64.exe)).
- ffmpeg, DeepFilterNet y los modelos se descargan desde Configuración › Audio o con `tools/Install-AudioTools.ps1`.
- `tools/Publish-Scrinium.ps1` y `tools/Publish-OcrApp.ps1` preparan los paquetes, con instalador si tienes Inno Setup 6. Para que
  los de x64 lleven su propio runtime de Visual C++, copia `msvcp140.dll`, `vcruntime140.dll` y `vcruntime140_1.dll` en
  `assets/vcredist/x64`.

### Pruebas

```
dotnet test tests/Scrinium.Tests
```

## Estructura

| Carpeta | Contenido |
| --- | --- |
| `src/Anaquel.App` | Aplicación de Windows (WPF) |
| `src/Scrinium.Core` | Lo común a todas: catálogo, reglas, proyectos, configuración compartida |
| `src/Scrinium.Search`, `.Feeds`, `.Ai`, `.Audio` | Índices y extractores, feeds y traducción, modelos de lenguaje, audio |
| `src/Scrinium.Ocr`, `src/Scrinium.Ocr.Windows` | OCR y operaciones con PDF |
| `src/Scrinium.Ocr.App` | Pedefinator (Avalonia) |
| `src/Scrinium.Server`, `src/Scrinium.Remote` | El servidor y su página web |
| `Mac` | Aplicación de macOS (Avalonia) |
| `Linux` | Núcleo de consola en .NET e interfaz Qt 6 |
| `extension` | Extensión para Edge y Chrome |
| `tests` | Pruebas |

## Licencia

Copyright © 2026 RFOG.

Scrinium es software libre: puedes redistribuirlo y modificarlo bajo los términos de la Licencia Pública General de GNU
publicada por la Free Software Foundation, ya sea la versión 3 o, a tu elección, cualquier versión posterior
(GPL-3.0-or-later). Se distribuye sin ninguna garantía. Texto completo en [LICENSE](LICENSE).

Los componentes de terceros conservan sus licencias: véase [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Scrinium es un proyecto independiente, sin relación con DEVONthink ni con sus autores.
