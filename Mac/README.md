# Scrinium para macOS

Aplicación Avalonia sobre las mismas bibliotecas que la de Windows (`../src/Scrinium.*`), con lo propio del sistema: Vision para el
OCR, WebKit, Llavero y Finder. Pide macOS 15 o posterior. El uso está en el [manual](docs/MANUAL.md).

## Compilar y probar

Con el SDK de .NET 10 y las herramientas de línea de órdenes de Xcode (hay ayudantes en Swift):

```sh
dotnet build AnaquelMac.sln
./scripts/run-demo.sh
```

`run-demo.sh` abre la aplicación con los documentos sintéticos de `DemoBase/` y un perfil aparte en `.demo-state/`, sin tocar tus
datos. Con `dotnet run --project src/Anaquel.Mac` se usa el perfil normal, `~/.Scrinium`.

## Instalar

```sh
./scripts/publish-macos-app.sh --release
./scripts/install-to-applications.sh
```

Genera `dist/Scrinium.app` para Apple Silicon y la copia a Aplicaciones. Para un Mac Intel, `--release --x64`. La firma es local
(ad hoc), sin notarizar; si tienes un certificado, indícalo en `ANAQUEL_SIGN_IDENTITY`. Pedefinator se empaqueta con
`./scripts/publish-ocr-app.sh`, y las herramientas de audio se instalan con `./scripts/install-audio-tools.sh`.
