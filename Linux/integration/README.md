# Integración con el escritorio (KDE Plasma, systemd de usuario)

Copias de lo instalado en el equipo de desarrollo; las rutas asumen `~/.local/bin` y `~/.local/share/Scrinium/app`.

```
dotnet publish src/Anaquel.Core.Cli/Anaquel.Core.Cli.csproj -c Release -o ~/.local/share/Scrinium/app --no-self-contained
cp scrinium-core scrinium-guardar-seleccion scrinium-captura-region ~/.local/bin/ && chmod +x ~/.local/bin/scrinium-*
cp *.desktop ~/.local/share/applications/
cp scrinium-web.service ~/.config/systemd/user/ && systemctl --user enable --now scrinium-web
scrinium-core web-password
```

- `scrinium-web.service`: interfaz web de solo lectura en `localhost:8787`. Cambiar `--publish` para elegir índices; añadir `--lan` para abrirla a la red (HTTP sin cifrar: solo red local o VPN).
- `scrinium-monitor.service`: mueve al Inbox lo que llegue a la carpeta vigilada (`scrinium-core monitor set-folder CARPETA`) y aplica las reglas marcadas `--auto`; avisa con `notify-send`. Sin carpeta ni reglas no hace nada.
- `scrinium-offline.timer` + `.service`: cada 15 min sincroniza las carpetas de Drive marcadas con `scrinium-core offline add` (nunca hace una primera sincronización por su cuenta). Instalar con `systemctl --user enable --now scrinium-offline.timer`.
- `scrinium-pairs.service`: carpetas emparejadas (`scrinium-core pairs add A B`): vigila las dos carpetas de cada pareja y las sincroniza unos segundos después de un cambio, más una revisión periódica (`pairs set --interval`). Relee `machine.json` cada 30 s. La pestaña «Carpetas emparejadas» lo activa al añadir una pareja; a mano: `systemctl --user enable --now scrinium-pairs`.
- Atajos: Preferencias del sistema › Atajos › Añadir nuevo › Aplicación, y elegir «Scrinium: guardar selección» y «Scrinium: captura de región».
- `~/.local/bin` debe estar en el `PATH` para usar `scrinium-core` desde la terminal.
