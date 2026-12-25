# Scrinium para Linux

Dos piezas: `scrinium-core`, el núcleo de consola en .NET 10 con las mismas bibliotecas que Windows y macOS, y una interfaz Qt 6 para
KDE que se lo pide todo. Va por detrás de las otras dos aplicaciones.

```
dotnet build
dotnet run --project src/Anaquel.Core.Cli -- help
```

- Interfaz: [shell/README.md](shell/README.md)
- Servicios, atajos y lanzadores: [integration/README.md](integration/README.md)
- Paquete para Arch: [packaging/README.md](packaging/README.md)
