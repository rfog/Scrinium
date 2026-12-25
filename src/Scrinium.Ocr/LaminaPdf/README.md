# LaminaPDF (código de terceros)

Enlaces de .NET de [LaminaPDF](https://github.com/SecureCMD/laminapdf) (MIT, `LICENSE`), copiados sin cambios de `bindings/dotnet/LaminaPdf` del commit de `COMMIT`, y su biblioteca nativa en `runtimes/<rid>/native`.

- `*.patch`: correcciones nuestras sobre ese commit, hasta que estén en LaminaPDF. La biblioteca se compila con ellas.
- Compilar: `tools/Build-LaminaPdf.ps1` (Windows x64) o `tools/build-laminapdf.sh` (Mac y Linux; con `--x64`, la de Intel desde un Apple Silicon). Sin biblioteca para un equipo, Scrinium usa PdfPig.
- `THIRD-PARTY.md` y `licenses/`: avisos de las bibliotecas que lleva dentro.
