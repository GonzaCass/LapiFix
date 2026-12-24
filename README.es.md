[English](README.md) | **Español**

# LapiFix

Mirá cómo está tu PC con Windows, reparala con las herramientas de Microsoft y descubrí qué te ocupa el disco, la conexión o los fotogramas. Funciona en Windows 10 y 11.

![LapiFix](docs/screenshot.png)

## Funciones

- **Resumen**: uso de procesador, memoria, disco y red en vivo, un gráfico del último minuto, unidades, adaptadores y los procesos con más actividad. Se puede pausar.
- **Optimizar**: revisa inicio rápido, archivo de paginación, energía, TRIM y desgaste del SSD, velocidad de la RAM, monitores y programas en la placa integrada, hercios, grabación de juegos y programas de inicio. Mide qué programas escriben más en el disco y avisa si tu driver de Nvidia o AMD es uno de los que escribían de más. Analizar no cambia nada: cada ajuste pide confirmación y se puede deshacer.
- **Reparación**: 18 operaciones agrupadas por tema, con SFC, DISM, CHKDSK, restablecimientos de red, la caché de la Store y los servicios de búsqueda, actualización e impresión. Cada una indica si *solo revisa* o si *repara*. Las reparaciones muestran el comando exacto y piden confirmación, y todo queda registrado en `%LOCALAPPDATA%\LapiFix\Registros`.
- **Almacenamiento**: encuentra los archivos más grandes, los que no se modifican hace más de 90 días y los repetidos exactos (comparados con SHA-256). LapiFix nunca borra archivos.
- **BitLocker**: muestra qué discos están cifrados y les quita la protección, con progreso y pausa. Los discos bloqueados se abren con tu contraseña o clave de recuperación, que LapiFix no guarda.
- **Red por proceso**: velocidad y totales TCP y UDP de cada programa, prueba del router y de DNS, y un límite de subida por programa que dura hasta reiniciar.
- **Tirones**: registra saltos de fotogramas, del compositor y de audio con [Stuttometer](https://github.com/xdr0p/stuttometer) y muestra las causas probables. También abre informes JSON y JSONL que ya tengas.
- **Actualización automática**: consulta GitHub Releases e instala la versión nueva con un clic.

![Optimizar](docs/optimize.png)

![BitLocker](docs/bitlocker.png)

![Reparación](docs/repair.png)

## Para tener en cuenta

- La mayoría de las reparaciones, el tráfico por proceso, el límite de subida y las capturas necesitan permisos de administrador. El botón **Abrir como administrador** vuelve a abrir LapiFix con ellos.
- El análisis de Optimizar funciona sin permisos de administrador, pero el desgaste del SSD y los cambios de inicio rápido, TRIM y paginación los necesitan. Los monitores no se revisan por escritorio remoto.
- Creá un punto de restauración antes de reparar. Restablecer TCP/IP o Winsock requiere reiniciar, y si tenías IP o DNS manuales hay que cargarlos de nuevo.
- Quitar BitLocker no borra archivos, pero los deja legibles para cualquiera que tenga el disco. Puede tardar horas; Windows continúa solo aunque cierres LapiFix.
- El límite de subida no afecta las descargas.
- Stuttometer es un proyecto aparte, con su propia licencia, y no viene incluido. La primera vez bajá su ZIP oficial v0.16.2 y elegilo cuando LapiFix lo pida. LapiFix comprueba el SHA-256 del archivo antes de usarlo.

## Descarga

Bajá `LapiFix-Setup-0.5.0.exe` desde [Releases](https://github.com/GonzaCass/LapiFix/releases/latest). Se instala para tu usuario en `%LOCALAPPDATA%\Programs\LapiFix`, sin permisos de administrador. También está el portable `LapiFix-0.5.0-portable-windows-x64.exe`.

**Requisitos**: Windows 10 u 11 (x64) con WebView2, que viene con Windows 11 y con Edge. .NET ya está incluido.

## Compilar

Hacen falta el SDK de .NET 8, Node e [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
cd web; npm install; cd ..
./build.ps1
```

El portable y el instalador quedan en `dist/`. La interfaz se hace con React y Tailwind desde `web/`; su resultado está incluido en el repositorio, así que `dotnet run` funciona sin Node.

## Licencia

[MIT](LICENSE)
