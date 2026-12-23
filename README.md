**English** | [Español](README.es.md)

# LapiFix

See how your Windows PC is doing, repair it with Microsoft's own tools and find out what is using your disk, your connection or your frames. Works on Windows 10 and 11.

![LapiFix](docs/screenshot.png)

## Features

- **Overview**: live CPU, memory, disk and network usage, a one-minute chart, drives, adapters and the busiest processes. You can pause it.
- **Repair**: 18 operations grouped by topic, using SFC, DISM, CHKDSK, network resets, the Store cache and the search, update and print services. Each one is marked as *checks only* or *repairs*. Repairs show the exact command and ask for confirmation, and every run is logged in `%LOCALAPPDATA%\LapiFix\Registros`.
- **Storage**: finds the largest files, files untouched for more than 90 days, and exact duplicates (compared by SHA-256). LapiFix never deletes files.
- **Network per process**: TCP and UDP speed and totals for each program, a router and DNS check, and an upload limit per program that lasts until you restart.
- **Stutter**: records frame, compositor and audio hitches with [Stuttometer](https://github.com/xdr0p/stuttometer) and shows the likely causes. It also opens existing JSON and JSONL reports.
- **Automatic updates**: checks GitHub Releases and installs the new version in one click.

![Repair](docs/repair.png)

## Good to know

- The interface is in Spanish.
- Most repairs, per-process traffic, upload limits and stutter captures need administrator rights. The **Abrir como administrador** button reopens LapiFix with them.
- Create a restore point before repairing. Resetting TCP/IP or Winsock needs a restart, and a manual IP or DNS setup has to be entered again.
- The upload limit does not affect downloads.
- Stuttometer is a separate project under its own license and is not included. The first time, download its official v0.16.2 ZIP and pick it when LapiFix asks. LapiFix checks the file's SHA-256 before using it.

## Download

Download `LapiFix-Setup-0.3.0.exe` from [Releases](https://github.com/GonzaCass/LapiFix/releases/latest). It installs for your user in `%LOCALAPPDATA%\Programs\LapiFix` without admin rights. A portable `LapiFix-0.3.0-portable-windows-x64.exe` is also available.

**Requirements**: Windows 10 or 11 (x64) with WebView2, which ships with Windows 11 and Edge. .NET is included.

## Build from source

You need the .NET 8 SDK, Node and [Inno Setup 6](https://jrsoftware.org/isinfo.php).

```powershell
cd web; npm install; cd ..
./build.ps1
```

The portable executable and the installer are written to `dist/`. The interface is built with React and Tailwind from `web/`; its output is committed, so `dotnet run` works without Node.

## License

[MIT](LICENSE)
