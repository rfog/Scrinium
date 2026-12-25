# Paquete para Arch

## Compilar e instalar de una vez

```
Linux/packaging/compilar-e-instalar.sh
```

Pasa las pruebas, compila el núcleo y la interfaz desde esta copia del repositorio, genera el paquete e instala con
`sudo pacman -U`. Si algo falla se detiene y no instala nada. Después actualiza la copia del núcleo que usan los atajos
de captura (`~/.local/share/Scrinium/app`), si existe, y reinicia `scrinium-monitor` si está en marcha.
Opciones: `--sin-pruebas` y `--sin-instalar`. La versión del paquete es `0.1.<número de commits>`, así que cada commit
nuevo da una versión mayor; con cambios sin commit se repite el número y pacman reinstala.

## A mano

`makepkg -si` en esta carpeta compila el árbol de trabajo (núcleo .NET + interfaz Qt/KF6) y lo instala en `/usr`:
`scrinium` (interfaz), `scrinium-core` (lanzador del núcleo en `/usr/lib/scrinium`) y los servicios de usuario
`scrinium-monitor`, `scrinium-offline` (+ temporizador) y `scrinium-web` en `/usr/lib/systemd/user` (no se activan solos).
`scrinium-web.service` publica los índices que indique su línea `ExecStart`: edítalo (`systemctl --user edit --full scrinium-web`) o usa Configuración › Web.
