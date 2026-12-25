# Avisos de terceros

Scrinium se distribuye bajo la licencia GPL-3.0-or-later (véase [LICENSE](LICENSE)). Incluye o usa los componentes
siguientes, cada uno bajo su propia licencia.

## Incluidos en este repositorio

### PDF.js

`assets/pdfjs/` es la distribución de PDF.js 6.3.289, con sus ficheros de licencia. `scrinium-*` y `anaquel.css` son de Scrinium.

| Componente | Licencia | Fichero de licencia |
| --- | --- | --- |
| PDF.js (Mozilla) | Apache-2.0 | `assets/pdfjs/LICENSE` |
| CMaps de Adobe | BSD-3-Clause | `assets/pdfjs/web/cmaps/LICENSE` |
| Perfil ICC CGATS001 | CC0-1.0 | `assets/pdfjs/web/iccs/LICENSE` |
| Fuentes Foxit (PDFium) | BSD-3-Clause | `assets/pdfjs/web/standard_fonts/LICENSE_FOXIT` |
| Fuentes Liberation (Red Hat) | GPL-2.0 con excepciones para fuentes | `assets/pdfjs/web/standard_fonts/LICENSE_LIBERATION` |
| JBIG2 (PDFium) | BSD-3-Clause | `assets/pdfjs/web/wasm/LICENSE_JBIG2` |
| OpenJPEG | BSD-2-Clause | `assets/pdfjs/web/wasm/LICENSE_OPENJPEG` |
| qcms | MIT | `assets/pdfjs/web/wasm/LICENSE_QCMS` |
| QuickJS (compilado a wasm) | MIT | Sin fichero propio en la distribución de PDF.js |
| Adaptadores wasm de PDF.js | Apache-2.0 | `assets/pdfjs/web/wasm/LICENSE_PDFJS_*` |

Las fuentes Liberation son ficheros independientes que el visor carga como datos: se distribuyen junto a Scrinium, no
forman parte de él y siguen bajo su propia licencia. Su código fuente está en
<https://github.com/liberationfonts/liberation-fonts>.

### LaminaPDF

`src/Scrinium.Ocr/LaminaPdf/` contiene los enlaces de .NET y las bibliotecas nativas de
[LaminaPDF](https://github.com/SecureCMD/laminapdf) (MIT, © 2026 SECURE CODE METADYNAMICS SL), compiladas con los parches de esa carpeta. Los
componentes que llevan dentro (libdeflate, zlib, FreeType, libjpeg-turbo, OpenJPEG, Brotli, Little-CMS, fuentes Liberation y datos de
PDFium) y sus textos están en `THIRD-PARTY.md` y `licenses/`, en la misma carpeta.

### Otros

| Componente | Licencia | Dónde |
| --- | --- | --- |
| KaTeX 0.16.11 | MIT | `src/Scrinium.Feeds/Assets/katex.min.js`, con `katex.LICENSE.txt` al lado |
| Material Design Icons (Pictogrammers) | Apache-2.0 | Trazados de iconos en `src/Scrinium.Core/FileKinds.cs` y `Mac/src/Anaquel.Mac/MacIcons.Data.cs` |

## Paquetes NuGet

No están en el repositorio: se descargan al compilar. Lista generada de la restauración de todos los proyectos, incluidas las
pruebas; cuando un paquete sale con dos versiones, cada proyecto usa la suya.

| Paquete | Versión | Licencia |
| --- | --- | --- |
| Acornima | 1.7.0 | BSD-3-Clause |
| AngleSharp | 1.11.1 | MIT |
| AngleSharp.Css | 1.6.0 | MIT |
| Avalonia | 12.1.4 | MIT |
| Avalonia.Angle.Windows.Natives | 2.1.27548.20260419 | BSD-3-Clause |
| Avalonia.BuildServices | 11.3.2 | MIT |
| Avalonia.Controls.WebView | 12.1.1 | MIT |
| Avalonia.Desktop | 12.1.4 | MIT |
| Avalonia.FreeDesktop | 12.1.4 | MIT |
| Avalonia.FreeDesktop.AtSpi | 12.1.4 | MIT |
| Avalonia.HarfBuzz | 12.1.4 | MIT |
| Avalonia.Native | 12.1.4 | MIT |
| Avalonia.Remote.Protocol | 12.1.4 | MIT |
| Avalonia.Skia | 12.1.4 | MIT |
| Avalonia.Themes.Fluent | 12.1.4 | MIT |
| Avalonia.Win32 | 12.1.4 | MIT |
| Avalonia.X11 | 12.1.4 | MIT |
| HarfBuzzSharp | 8.3.1.3 | MIT |
| HarfBuzzSharp.NativeAssets.Linux | 8.3.1.3 | MIT |
| HarfBuzzSharp.NativeAssets.macOS | 8.3.1.3 | MIT |
| HarfBuzzSharp.NativeAssets.WebAssembly | 8.3.1.3 | MIT |
| HarfBuzzSharp.NativeAssets.Win32 | 8.3.1.3 | MIT |
| HtmlSanitizer | 11.0.90 | MIT |
| J2N | 2.1.0 | Apache-2.0 |
| Jint | 4.17.0 | BSD-2-Clause |
| Lucene.Net | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Analysis.Common | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Highlighter | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Memory | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Queries | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.QueryParser | 4.8.0-beta00017 | Apache-2.0 |
| Lucene.Net.Sandbox | 4.8.0-beta00017 | Apache-2.0 |
| Markdig | 0.37.0 | BSD-2-Clause |
| MaterialDesignColors | 5.3.2 | MIT |
| MaterialDesignThemes | 5.3.2 | MIT |
| MicroCom.Runtime | 0.11.6 | MIT |
| Microsoft.CodeCoverage | 17.14.1 | MIT |
| Microsoft.Data.Sqlite | 10.0.16 | MIT |
| Microsoft.Data.Sqlite.Core | 10.0.16 | MIT |
| Microsoft.Extensions.AI.Abstractions | 10.2.0 | MIT |
| Microsoft.Extensions.Configuration.Abstractions | 8.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection | 6.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection | 8.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 6.0.0 | MIT |
| Microsoft.Extensions.DependencyInjection.Abstractions | 8.0.0 | MIT |
| Microsoft.Extensions.Logging | 6.0.0 | MIT |
| Microsoft.Extensions.Logging | 8.0.0 | MIT |
| Microsoft.Extensions.Logging.Abstractions | 6.0.0 | MIT |
| Microsoft.Extensions.Logging.Abstractions | 8.0.0 | MIT |
| Microsoft.Extensions.Options | 6.0.0 | MIT |
| Microsoft.Extensions.Options | 8.0.0 | MIT |
| Microsoft.Extensions.Primitives | 6.0.0 | MIT |
| Microsoft.Extensions.Primitives | 8.0.0 | MIT |
| Microsoft.IO.RecyclableMemoryStream | 3.0.1 | MIT |
| Microsoft.ML.OnnxRuntime | 1.32.0 | MIT |
| Microsoft.ML.OnnxRuntime.Managed | 1.32.0 | MIT |
| Microsoft.ML.Tokenizers | 3.0.0 | MIT |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| Microsoft.TestPlatform.ObjectModel | 17.14.1 | MIT |
| Microsoft.TestPlatform.TestHost | 17.14.1 | MIT |
| Microsoft.Web.WebView2 | 1.0.4258.31 | BSD-3-Clause |
| Microsoft.Xaml.Behaviors.Wpf | 1.1.77 | MIT |
| NAudio.Core | 2.2.1 | MIT |
| NAudio.WinMM | 2.2.1 | MIT |
| Newtonsoft.Json | 13.0.3 | MIT |
| PdfPig | 0.1.16 | Apache-2.0 |
| PDFsharp | 6.1.1 | MIT |
| PuppeteerSharp | 20.2.4 | MIT |
| PuppeteerSharp | 25.13.1 | MIT |
| ReactiveExtensionsSharp | 0.3.0 | MIT |
| ReverseMarkdown | 6.2.1 | MIT |
| SkiaSharp | 3.119.4 | MIT |
| SkiaSharp.NativeAssets.Linux | 3.119.4 | MIT |
| SkiaSharp.NativeAssets.macOS | 3.119.4 | MIT |
| SkiaSharp.NativeAssets.WebAssembly | 3.119.4 | MIT |
| SkiaSharp.NativeAssets.Win32 | 3.119.4 | MIT |
| SmartReader | 0.11.1 | Apache-2.0 |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.14 | Apache-2.0 |
| SQLitePCLRaw.core | 2.1.14 | Apache-2.0 |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.14 | Apache-2.0 |
| SQLitePCLRaw.provider.e_sqlite3 | 2.1.14 | Apache-2.0 |
| System.Diagnostics.EventLog | 10.0.16 | MIT |
| System.Numerics.Tensors | 9.0.0 | MIT |
| System.ServiceProcess.ServiceController | 10.0.16 | MIT |
| Tmds.DBus.Protocol | 0.94.1 | MIT |
| WebDriverBiDi | 0.0.61 | MIT |
| Whisper.net | 1.9.1 | MIT |
| Whisper.net.Runtime | 1.9.1 | MIT |
| Whisper.net.Runtime.CoreML | 1.9.1 | MIT |
| Whisper.net.Runtime.Metal | 1.9.1 | MIT |
| Whisper.net.Runtime.Vulkan | 1.9.1 | MIT |
| xunit | 2.9.3 | Apache-2.0 |
| xunit.abstractions | 2.0.3 | Apache-2.0 |
| xunit.analyzers | 1.18.0 | Apache-2.0 |
| xunit.assert | 2.9.3 | Apache-2.0 |
| xunit.core | 2.9.3 | Apache-2.0 |
| xunit.extensibility.core | 2.9.3 | Apache-2.0 |
| xunit.extensibility.execution | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |

## Interfaz de Linux

Enlaza con bibliotecas del sistema, que no se distribuyen aquí: Qt 6 (LGPL-3.0, y GPL-3.0 en algunos módulos) y KDE
Frameworks 6 (LGPL). La vista previa carga Okular (GPL) como componente si está instalado.

## Herramientas externas (no se distribuyen)

Se instalan o descargan aparte, cada una bajo su licencia: FFmpeg, yt-dlp, DeepFilterNet, los modelos de Whisper (whisper.cpp), el
modelo multilingual-e5-small, Tesseract, Calibre, Chromium y, según el sistema, Poppler, ImageMagick, LibreOffice y rclone. El
runtime de WebView2 y el de Visual C++ son componentes de Microsoft instalados en el sistema.

## Marcas

DEVONthink, Calibre y otros nombres citados son marcas de sus propietarios. Scrinium es un proyecto independiente, sin relación
con ellos.
