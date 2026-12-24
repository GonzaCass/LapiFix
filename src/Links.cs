using System.ComponentModel;
using System.Diagnostics;

namespace LapiFix;

/// <summary>Destinos que la interfaz puede abrir. Solo se aceptan los de esta lista.</summary>
internal static class Links
{
    private static string Sys(string file) => Path.Combine(Environment.SystemDirectory, file);
    private static readonly string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    internal static void Open(string key)
    {
        (string target, string arguments) = key switch
        {
            "restore" => (Sys("SystemPropertiesProtection.exe"), ""),
            "taskmgr" => (Sys("Taskmgr.exe"), ""),
            "folders" => (Sys("control.exe"), "folders"),
            "recycle" => (explorer, "shell:RecycleBinFolder"),
            "troubleshoot" => ("ms-settings:troubleshoot", ""),
            "recovery" => ("ms-settings:recovery", ""),
            "printers" => ("ms-settings:printers", ""),
            "network" => ("ms-settings:network-status", ""),
            "cleanup" => (Environment.OSVersion.Version.Build >= 22000 ? "ms-settings:storagerecommendations" : "ms-settings:storagesense", ""),
            "graphics" => ("ms-settings:display-advancedgraphics", ""),
            "display" => ("ms-settings:display-advanced", ""),
            "power" => ("ms-settings:powersleep", ""),
            "startup" => ("ms-settings:startupapps", ""),
            "update" => ("ms-settings:windowsupdate", ""),
            "bitlocker" => BitLocker.Settings is { Length: > 0 } settings ? (settings, "") : (Sys("control.exe"), "/name Microsoft.BitLockerDriveEncryption"),
            "recoveryKey" => ("https://aka.ms/myrecoverykey", ""),
            "nvidia" => ("https://www.nvidia.com/es-la/drivers/", ""),
            "amd" => ("https://www.amd.com/es/support/download/drivers.html", ""),
            "logs" => (Folder(WindowsTools.LogFolder), ""),
            "captures" => (Folder(StutterCapture.Folder), ""),
            "engine" => ("https://github.com/xdr0p/stuttometer/releases/tag/v0.16.2", ""),
            "webview2" => ("https://developer.microsoft.com/microsoft-edge/webview2/", ""),
            "releases" => ($"https://github.com/{Updater.Repository}/releases/latest", ""),
            _ => throw new ArgumentException("Destino desconocido.")
        };
        Start(target, arguments);
    }

    /// <summary>Abre el Explorador con el archivo seleccionado, sin ejecutarlo.</summary>
    internal static void Reveal(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("El archivo ya no está en esa carpeta.");
        Start(explorer, $"/select,\"{path}\"");
    }

    private static string Folder(string path) => Directory.CreateDirectory(path).FullName;

    private static void Start(string target, string arguments)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true }); }
        catch (Win32Exception error) { throw new InvalidOperationException($"Windows no pudo abrirlo: {error.Message}"); }
    }
}
