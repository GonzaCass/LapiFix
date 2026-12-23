using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;

namespace LapiFix;

internal sealed record RepairAction(string Name, string Description, bool ChangesSystem, string Program, string[] Arguments,
    string Category = "Sistema", bool RequiresAdmin = true)
{
    public string Command => $"{Path.GetFileName(Program)} {string.Join(' ', Arguments)}".TrimEnd();
    public string Kind => ChangesSystem ? "Reparación" : "Diagnóstico";
}

internal static class WindowsTools
{
    internal static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapiFix");
    internal static string LogFolder { get; } = Path.Combine(DataFolder, "Registros");
    private const string PowerShell = "WindowsPowerShell/v1.0/powershell.exe";
    private static readonly string systemDrive = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');

    internal static IReadOnlyList<RepairAction> Actions { get; } =
    [
        new("Comprobar archivos de Windows", "Busca daños en los archivos protegidos del sistema.",
            false, "sfc.exe", ["/verifyonly"]),
        new("Comprobar la imagen de Windows", "Busca daños en el almacén de componentes con DISM.",
            false, "dism.exe", ["/Online", "/Cleanup-Image", "/ScanHealth"]),
        new("Reparar la imagen de Windows", "Restaura componentes dañados. Puede descargar archivos desde Windows Update.",
            true, "dism.exe", ["/Online", "/Cleanup-Image", "/RestoreHealth"]),
        new("Reparar archivos de Windows", "Busca daños y reemplaza archivos protegidos cuando es posible.",
            true, "sfc.exe", ["/scannow"]),
        new("Crear un punto de restauración", "Usa Protección del sistema. Windows puede limitar la creación a un punto por día.",
            true, PowerShell, Script("Checkpoint-Computer -Description 'Antes de LapiFix' -RestorePointType MODIFY_SETTINGS")),
        new("Vaciar la caché DNS", "Elimina las resoluciones DNS guardadas. Útil cuando un dominio apunta a una IP anterior.",
            true, "ipconfig.exe", ["/flushdns"], "Red"),
        new("Ver configuración TCP/IP", "Registra adaptadores, direcciones, DNS y DHCP del equipo.",
            false, "ipconfig.exe", ["/all"], "Red", false),
        new("Renovar la configuración DHCP", "Pide una nueva concesión a los adaptadores con DHCP. La red puede interrumpirse temporalmente.",
            true, "ipconfig.exe", ["/renew"], "Red"),
        new("Restablecer Winsock", "Restaura el catálogo de sockets de Windows. Reiniciá Windows después del comando.",
            true, "netsh.exe", ["winsock", "reset"], "Red"),
        new("Restablecer TCP/IP", "Restablece parámetros de red. Tené a mano la configuración manual de IP y DNS. Requiere reiniciar.",
            true, "netsh.exe", ["int", "ip", "reset"], "Red"),
        new("Comprobar el disco del sistema", "Ejecuta CHKDSK en modo de lectura. Informa problemas del sistema de archivos.",
            false, "chkdsk.exe", [systemDrive], "Discos"),
        new("Estado de discos físicos", "Consulta el estado de salud y operación informado por el subsistema de almacenamiento.",
            false, PowerShell, Script("Get-PhysicalDisk | Format-Table FriendlyName,MediaType,HealthStatus,OperationalStatus,Size -AutoSize"), "Discos"),
        new("Analizar el almacén de componentes", "DISM indica cuánto ocupa WinSxS e informa si recomienda una limpieza.",
            false, "dism.exe", ["/Online", "/Cleanup-Image", "/AnalyzeComponentStore"], "Discos"),
        new("Vaciar la caché de Microsoft Store", "Usa la herramienta de Microsoft. La tienda puede abrirse al finalizar.",
            true, "wsreset.exe", [], "Aplicaciones", false),
        new("Reiniciar la búsqueda de Windows", "Reinicia el servicio de búsqueda. La indexación puede tardar en recuperarse.",
            true, PowerShell, Script("Restart-Service -Name WSearch"), "Aplicaciones"),
        new("Reiniciar Windows Update", "Reinicia el servicio de actualización de Windows. Esperá a que terminen las instalaciones activas.",
            true, PowerShell, Script("Restart-Service -Name wuauserv"), "Actualizaciones"),
        new("Consultar errores de Windows Update", "Muestra hasta veinte errores o advertencias recientes del registro de actualización.",
            false, PowerShell, Script("$e = Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-WindowsUpdateClient/Operational'; Level=2,3} -MaxEvents 20 -ErrorAction SilentlyContinue; if ($e) { $e | Format-List TimeCreated,Id,Message } else { 'No hay errores ni advertencias registrados.' }"), "Actualizaciones"),
        new("Reiniciar la cola de impresión", "Reinicia la cola de impresión. Puede interrumpir trabajos en curso.",
            true, PowerShell, Script("Restart-Service -Name Spooler"), "Impresión")
    ];

    internal static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal static string StatusFor(int code) => code switch
    {
        0 => "Comando finalizado",
        3010 => "Comando finalizado. Windows solicita reiniciar",
        1641 => "Comando finalizado. Windows inició un reinicio",
        _ => $"El comando devolvió un error ({code})"
    };

    internal static async Task<string> RunAsync(RepairAction action, Action<string> onOutput)
    {
        if (action.RequiresAdmin && !IsAdministrator)
            throw new InvalidOperationException("La operación requiere permisos de administrador.");
        Directory.CreateDirectory(LogFolder);
        string logPath = Path.Combine(LogFolder, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss_fff}_{Path.GetFileNameWithoutExtension(action.Program)}.txt");
        using var operation = new FileStream(Path.Combine(LogFolder, ".operacion"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var logStream = new FileStream(logPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var log = new StreamWriter(logStream, new UTF8Encoding(true)) { AutoFlush = true };
        log.WriteLine($"[{DateTimeOffset.Now:O}] {action.Command}");

        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, action.Program))
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = action.Program == "sfc.exe" ? Encoding.Unicode :
                action.Program == PowerShell ? Encoding.UTF8 : Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
            StandardErrorEncoding = action.Program == PowerShell ? Encoding.UTF8 : Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
        };
        foreach (string argument in action.Arguments) start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows no inició el comando.");
        Exception? logError = null;
        var stdout = ReadOutput(process.StandardOutput);
        var stderr = ReadOutput(process.StandardError);
        await Task.WhenAll(process.WaitForExitAsync(), stdout, stderr).ConfigureAwait(false);

        string status = $"{StatusFor(process.ExitCode)} · Código {process.ExitCode}";
        log.WriteLine($"[{DateTimeOffset.Now:O}] {status}");
        if (logError is not null)
            throw new IOException($"{status}. El registro local está incompleto.", logError);
        return status;

        async Task ReadOutput(StreamReader reader)
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                lock (log)
                {
                    try { log.WriteLine(line); }
                    catch (IOException error) { logError ??= error; }
                    onOutput(line);
                }
            }
        }
    }

    private static string[] Script(string command) =>
        ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
            "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ErrorActionPreference = 'Stop'; " + command];

    internal static async Task<(int Code, string Output, string Error)> RunPowerShellAsync(string script,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, PowerShell))
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.SystemDirectory,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in Script(script)) start.ArgumentList.Add(argument);
        if (environment is not null)
            foreach (var (key, value) in environment) start.Environment[key] = value;

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows no inició PowerShell.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(process.WaitForExitAsync(), output, error).ConfigureAwait(false);
        return (process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }
}
