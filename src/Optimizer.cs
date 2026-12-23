using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LapiFix;

/// <summary>Un cambio que LapiFix sabe hacer y deshacer.</summary>
internal sealed record Fix(string Id, string Label, string Explain, string Change, bool Admin, bool Restart);
internal sealed record Link(string Label, string Target);
/// <param name="Status">warn: conviene resolverlo; suggest: se puede mejorar; info: para saber; ok: está bien.</param>
internal sealed record Finding(string Id, string Category, string Status, string Title, string Detail, string? Value = null, Fix? Fix = null, Link? Link = null, bool Undo = false);
internal sealed record Writer(string Name, double Rate, long Bytes);
internal sealed record DiskWrites(int Number, string Name, bool System, bool? Ssd, double Rate, long SinceBoot);
internal sealed record GpuProgram(string Name, string Path, long Memory, bool CanChange, bool Preferred);
internal sealed record WriteSample(double Seconds, IReadOnlyList<Writer> Writers, IReadOnlyList<DiskWrites> Disks);

internal sealed class Optimizer
{
    private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
    private const string MemoryKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";
    private const string FileSystemKey = @"SYSTEM\CurrentControlSet\Control\FileSystem";
    private const string DisplayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string GpuPreferences = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string GameDvr = @"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string Automatic = @"?:\pagefile.sys";
    private static readonly Guid saver = new("a1841308-3541-4fab-bc81-f71556f20b4a"), balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly string undoPath = Path.Combine(WindowsTools.DataFolder, "optimizacion.json");
    private static readonly string systemDrive = Path.GetPathRoot(Environment.SystemDirectory)![..2];

    private HashSet<string> knownPrograms = new(StringComparer.OrdinalIgnoreCase);

    internal async Task<object> Scan(int seconds, CancellationToken cancellation)
    {
        var details = Task.Run(ReadDetails, cancellation);
        var writes = await Measure(seconds, cancellation);
        var info = await details;
        return await Task.Run(() => Report(writes, info), cancellation);
    }

    // ---- Escrituras ----

    internal static async Task<WriteSample> Measure(int seconds, CancellationToken cancellation)
    {
        var (before, disks, clock) = (Hardware.Writes(), Hardware.Disks(), Stopwatch.StartNew());
        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(seconds, 5, 120)), cancellation);
        double elapsed = clock.Elapsed.TotalSeconds;
        var start = before.ToDictionary(p => (p.Id, p.Started), p => p.Written);
        var writers = Hardware.Writes()
            .Select(p => (p.Name, Bytes: p.Written - start.GetValueOrDefault((p.Id, p.Started), 0)))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new Writer(g.First().Name, g.Sum(p => p.Bytes) / elapsed, g.Sum(p => p.Bytes)))
            .Where(w => w.Bytes > 0).OrderByDescending(w => w.Bytes).ToArray();
        int system = Hardware.DiskOf(systemDrive);
        var rates = Hardware.Disks().Select(d => new DiskWrites(d.Number, $"Disco {d.Number}", d.Number == system, d.Rotates is { } r ? !r : null,
            Math.Max(0, d.Written - (disks.FirstOrDefault(o => o.Number == d.Number)?.Written ?? d.Written)) / elapsed, d.Written)).ToArray();
        return new WriteSample(elapsed, writers, rates);
    }

    private sealed record Details(IReadOnlyList<(int Number, string Name)> Disks, IReadOnlyList<(int Speed, int Running)> Memory,
        IReadOnlyList<(int Disk, int Wear, int Hours)> Wear, IReadOnlyList<(int Process, string Luid, long Bytes)> GpuUse);

    /// <summary>Lo que solo informa WMI. Si algo falla, ese dato queda vacío y el resto del análisis sigue.</summary>
    private static async Task<Details> ReadDetails()
    {
        const string script = """
            $ErrorActionPreference = 'SilentlyContinue'
            $wear = @(Get-PhysicalDisk | ForEach-Object { $c = $_ | Get-StorageReliabilityCounter; if ($c -and $c.Wear -ne $null) { @{ d = [int]$_.DeviceId; w = [int]$c.Wear; h = [int]$c.PowerOnHours } } })
            @{ disks = @(Get-PhysicalDisk | ForEach-Object { @{ d = [int]$_.DeviceId; n = "$($_.FriendlyName)" } })
               ram = @(Get-CimInstance Win32_PhysicalMemory | ForEach-Object { @{ s = [int]$_.Speed; c = [int]$_.ConfiguredClockSpeed } })
               wear = $wear
               gpu = @(Get-CimInstance Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory | ForEach-Object { @{ n = $_.Name; b = [long]$_.DedicatedUsage + [long]$_.SharedUsage } })
            } | ConvertTo-Json -Depth 4 -Compress
            """;
        try
        {
            var (_, output, _) = await WindowsTools.RunPowerShellAsync(script);
            using var json = JsonDocument.Parse(output);
            var root = json.RootElement;
            IEnumerable<JsonElement> List(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];
            var gpu = new List<(int, string, long)>();
            foreach (var item in List("gpu"))
                if (Regex.Match(item.GetProperty("n").GetString() ?? "", "^pid_(\\d+)_luid_(0x[0-9A-Fa-f]+_0x[0-9A-Fa-f]+)_") is { Success: true } m)
                    gpu.Add((int.Parse(m.Groups[1].Value), m.Groups[2].Value.ToUpperInvariant(), item.GetProperty("b").GetInt64()));
            return new Details([.. List("disks").Select(d => (d.GetProperty("d").GetInt32(), d.GetProperty("n").GetString() ?? ""))],
                [.. List("ram").Select(d => (d.GetProperty("s").GetInt32(), d.GetProperty("c").GetInt32()))],
                [.. List("wear").Select(d => (d.GetProperty("d").GetInt32(), d.GetProperty("w").GetInt32(), d.GetProperty("h").GetInt32()))], gpu);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception) { return new Details([], [], [], []); }
    }

    // ---- Informe ----

    private object Report(WriteSample writes, Details info)
    {
        var undo = ReadUndo();
        var disks = writes.Disks.Select(d => info.Disks.FirstOrDefault(n => n.Number == d.Number).Name is { Length: > 0 } name ? d with { Name = name } : d).ToArray();
        var system = disks.FirstOrDefault(d => d.System);
        bool remote = SystemInformation.TerminalServerSession;
        bool laptop = SystemInformation.PowerStatus.BatteryChargeStatus is var battery && !battery.HasFlag(BatteryChargeStatus.NoSystemBattery) && battery != BatteryChargeStatus.Unknown;
        // Por escritorio remoto, Windows repite la placa con otro identificador.
        var gpus = remote ? Hardware.Gpus().DistinctBy(g => g.Name).ToArray() : Hardware.Gpus();
        var found = new List<Finding>();

        FastStartup(found, system);
        Drivers(found, writes);
        Trim(found, system);
        Space(found);
        foreach (var (number, wear, hours) in info.Wear)
        {
            string name = disks.FirstOrDefault(d => d.Number == number)?.Name ?? $"Disco {number}";
            if (disks.FirstOrDefault(d => d.Number == number)?.Ssd != true) continue;
            found.Add(new($"wear{number}", "Disco", wear >= 80 ? "warn" : "ok", $"Desgaste de {name}",
                (wear >= 80 ? "Está cerca del final de la vida útil que calculó el fabricante. Hacé una copia de tus archivos." : "Es lo que informa el propio disco sobre su vida útil.") + (hours > 0 ? $" Lleva {hours:N0} horas encendido." : ""), $"{wear}% usado"));
        }
        if (!WindowsTools.IsAdministrator && disks.Any(d => d.Ssd == true))
            found.Add(new("wear", "Disco", "info", "Desgaste del SSD", "Windows solo lo informa con permisos de administrador."));

        PageFile(found, system, disks);
        var slow = info.Memory.Where(m => m.Running > 0 && m.Running < m.Speed - 100).ToArray();
        if (slow.Length > 0)
            found.Add(new("ram", "Memoria", "suggest", "La memoria va más lenta de lo que puede", "Suele resolverse activando el perfil XMP o EXPO en la configuración de la BIOS o UEFI. LapiFix no lo puede cambiar desde Windows.", $"{slow[0].Running} de {slow[0].Speed} MT/s"));
        else if (info.Memory.Count > 0) found.Add(new("ram", "Memoria", "ok", "Velocidad de la memoria", "Funciona a la velocidad que informan los módulos, o más.", $"{info.Memory.Min(m => m.Running)} MT/s"));

        Power(found, laptop);
        var programs = Graphics(found, gpus, info, laptop, remote);
        Startup(found);

        return new
        {
            writes.Seconds, Remote = remote, Writers = writes.Writers.Take(8), Disks = disks, Laptop = laptop,
            Gpus = gpus.Select(g => new { g.Name, g.Dedicated, g.Memory, Displays = g.Displays.Count, Driver = DriverOf(g.Name) }), Programs = programs,
            Findings = found.Select(f => f with { Undo = undo.ContainsKey(f.Id) })
        };
    }

    private static void FastStartup(List<Finding> found, DiskWrites? system)
    {
        bool hibernates = Number(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled", 1) != 0;
        bool on = hibernates && Number(Registry.LocalMachine, PowerKey, "HiberbootEnabled", 0) != 0;
        if (!on) { found.Add(new("fastStartup", "Disco", "ok", "Inicio rápido apagado", "Al apagar, Windows no guarda una copia del sistema en el disco.")); return; }
        found.Add(new("fastStartup", "Disco", system?.Ssd == false ? "info" : "suggest", "Inicio rápido activado",
            system?.Ssd == false
                ? "Cada vez que apagás, Windows escribe en el disco una copia del sistema para arrancar antes. En un disco mecánico como el tuyo acelera bastante el arranque, así que conviene dejarlo."
                : "Cada vez que apagás, Windows escribe en el SSD una copia del sistema, que puede ocupar varios GB, para arrancar antes. En un SSD la diferencia de arranque suele ser de pocos segundos. Además, con esto apagar no reinicia Windows del todo.",
            null, new("fastStartup", "Desactivar", "La hibernación sigue disponible. El arranque puede tardar unos segundos más.", $@"HKLM\{PowerKey}\HiberbootEnabled = 0", true, false)));
    }

    // ---- Drivers de video con el error de escrituras ----

    /// <summary>"32.0.16.2114" es la forma en que Windows guarda la versión 621.14 de Nvidia.</summary>
    internal static decimal? NvidiaVersion(string raw)
    {
        string digits = raw.Replace(".", "");
        return digits.Length >= 5 && int.TryParse(digits[^5..], out int v) ? v / 100m : null;
    }

    internal static (string Status, string Detail) NvidiaRule(decimal version) => version switch
    {
        >= 621.14m and < 621.35m => ("warn", "Es una de las versiones reportadas por escribir sin parar en el registro nvlog.nvlgstg, incluso con la PC en reposo. Nvidia lo corrigió en la 621.40."),
        >= 621.35m and < 621.40m => ("suggest", "Es la corrección provisoria del error que escribía de más en el disco. Algunos usuarios contaron que vuelve después de unas horas. Pasá a la 621.40 o posterior."),
        >= 621.40m => ("ok", "Incluye la corrección de Nvidia para el error que escribía de más en el disco."),
        _ => ("ok", "Es anterior a las versiones reportadas por escribir de más en el disco (621.14 y 621.24). Si actualizás, pasá directo a la 621.40 o posterior.")
    };

    internal static (string Status, string Detail)? AmdRule(string version)
    {
        if (!Version.TryParse(version, out var v)) return null;
        if (v >= new Version(26, 11, 1)) return ("ok", "Incluye la corrección de AMD para el error que escribía de más en el disco.");
        return v >= new Version(26, 10, 1)
            ? ("warn", "Es una de las versiones en las que AMD confirmó escrituras constantes en el disco, sobre todo con placas RX 7000 o más nuevas. Se corrigió en Adrenalin 26.11.1.")
            : ("suggest", "AMD corrigió en Adrenalin 26.11.1 un error que escribía de más en el disco, sobre todo con placas RX 7000 o más nuevas. No está claro desde qué versión pasa, así que conviene actualizar.");
    }

    private static void Drivers(List<Finding> found, WriteSample writes)
    {
        foreach (var (name, driver, radeon) in InstalledDrivers())
        {
            bool nvidia = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
            if (nvidia && NvidiaVersion(driver) is { } version)
                Add("nvidia", name, version.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), NvidiaRule(version), ["NVDisplay.Container.exe", "nvcontainer.exe"], "nvidia");
            else if (radeon is not null && AmdRule(radeon) is { } rule)
                Add("amd", name, "Adrenalin " + radeon, rule, ["atieclxx.exe", "atiesrxx.exe", "RadeonSoftware.exe", "AMDRSServ.exe"], "amd");
        }

        void Add(string id, string name, string version, (string Status, string Detail) rule, string[] processes, string target)
        {
            if (found.Any(f => f.Id == id)) return;
            double rate = writes.Writers.Where(w => processes.Contains(w.Name, StringComparer.OrdinalIgnoreCase)).Sum(w => w.Rate);
            // 100 KB/s sostenidos son unos 8 GB por día.
            bool busy = rate > 100_000;
            string measured = busy ? $" En esta medición los procesos del driver escribieron {Size(rate)} por segundo, que serían {Size(rate * 86400)} por día si siguiera así. Medí un minuto más con la PC en reposo para confirmarlo."
                : " En esta medición los procesos del driver casi no escribieron.";
            string status = busy ? "warn" : rule.Status;
            found.Add(new(id, "Placa de video", status, $"Driver de {name}", rule.Detail + measured, version, null, status == "ok" ? null : new("Ir a la descarga oficial", target)));
        }
    }

    private static IEnumerable<(string Name, string Driver, string? Radeon)> InstalledDrivers()
    {
        var active = Hardware.Gpus().Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var root = Registry.LocalMachine.OpenSubKey(DisplayClass);
        foreach (string child in root?.GetSubKeyNames().Where(n => n.All(char.IsDigit)) ?? [])
        {
            using var key = root!.OpenSubKey(child);
            // Quedan entradas de placas que ya no están.
            if (key?.GetValue("DriverDesc") is string name && key.GetValue("DriverVersion") is string version && active.Contains(name.Trim()))
                yield return (name.Trim(), version, key.GetValue("RadeonSoftwareVersion") as string);
        }
    }
    private static string? DriverOf(string gpu) => InstalledDrivers().Where(d => d.Name.Equals(gpu, StringComparison.OrdinalIgnoreCase))
        .Select(d => d.Radeon is { } r ? "Adrenalin " + r : d.Name.Contains("NVIDIA") && NvidiaVersion(d.Driver) is { } v ? v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : d.Driver).FirstOrDefault();

    // ---- Disco y memoria ----

    private static void Trim(List<Finding> found, DiskWrites? system)
    {
        if (system?.Ssd == false) return;
        bool off = Number(Registry.LocalMachine, FileSystemKey, "DisableDeleteNotification", 0) != 0;
        found.Add(off
            ? new("trim", "Disco", "warn", "TRIM está desactivado", "Sin TRIM, el SSD no sabe qué espacio quedó libre: se vuelve más lento y se desgasta más.", null,
                new("trim", "Activar", "Es el valor normal de Windows.", "fsutil behavior set DisableDeleteNotify 0", true, false))
            : new("trim", "Disco", "ok", "TRIM activado", "Windows le avisa al SSD qué espacio quedó libre."));
    }

    private static void Space(List<Finding> found)
    {
        var drive = new DriveInfo(systemDrive);
        double percent = 100d * drive.AvailableFreeSpace / drive.TotalSize;
        bool critical = percent < 5 || drive.AvailableFreeSpace < 15L << 30, low = critical || percent < 10;
        found.Add(new("space", "Disco", critical ? "warn" : low ? "suggest" : "ok", low ? "Queda poco espacio en el disco del sistema" : "Espacio libre en el disco del sistema",
            low ? "Windows necesita lugar para actualizaciones y memoria virtual, y un SSD casi lleno rinde menos. Buscá qué ocupa más en Almacenamiento." : "Alcanza para actualizaciones y memoria virtual.",
            $"{Size(drive.AvailableFreeSpace)} libres", null, low ? new("Liberar espacio", "cleanup") : null));
    }

    internal static (string Status, string Title, string Detail) PageFileRule(string[] files, double use, bool slowDisk)
    {
        if (files.Length == 0) return ("warn", "El archivo de paginación está desactivado", "Si se llena la memoria, los programas se cierran sin aviso y Windows no puede guardar información de los errores. Conviene que lo maneje Windows.");
        if (files.Any(f => f.StartsWith('?'))) return ("ok", "Archivo de paginación automático", "Windows ajusta el tamaño según lo que haga falta. Es lo recomendado.");
        if (use > 0.85) return ("warn", "El archivo de paginación se queda corto", "Tiene un tamaño puesto a mano y desde que prendiste la PC llegó a usarse casi todo el límite de memoria. Si se llena, los programas fallan.");
        if (slowDisk) return ("suggest", "El archivo de paginación está en un disco mecánico", "Tu disco del sistema es un SSD: ahí respondería mucho más rápido cuando falte memoria.");
        return ("ok", "Archivo de paginación con tamaño fijo", "Lo configuraste a mano y alcanza para lo que usaste desde que prendiste la PC.");
    }

    private static void PageFile(List<Finding> found, DiskWrites? system, DiskWrites[] disks)
    {
        string[] files = PagingFiles();
        var (peak, limit, _) = Hardware.Commit();
        bool slow = system?.Ssd == true && files.Length > 0 && !files.Any(f => f.StartsWith('?')) &&
            files.All(f => f.Length > 1 && f[1] == ':' && disks.FirstOrDefault(d => d.Number == Hardware.DiskOf(f))?.Ssd == false);
        double use = limit > 0 ? (double)peak / limit : 0;
        var (status, title, detail) = PageFileRule(files, use, slow);
        found.Add(new("pageFile", "Memoria", status, title, detail, limit > 0 ? $"máximo usado: {Size(peak)} de {Size(limit)}" : null,
            status == "ok" ? null : new("pageFile", "Que lo maneje Windows", "Windows elige el disco y el tamaño.", $@"HKLM\{MemoryKey}\PagingFiles = {Automatic}", true, true)));
    }

    private static string[] PagingFiles()
    {
        using var key = Registry.LocalMachine.OpenSubKey(MemoryKey);
        return (key?.GetValue("PagingFiles") as string[] ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
    }

    // ---- Energía ----

    private static void Power(List<Finding> found, bool laptop)
    {
        var (scheme, name) = Hardware.PowerPlan();
        if (scheme == saver)
            found.Add(new("plan", "Energía", "suggest", "Plan de energía: ahorro", laptop ? "Alarga la batería, pero baja el rendimiento también cuando está enchufada." : "Baja el rendimiento del equipo. En una PC de escritorio casi no ahorra.", name,
                new("plan", "Usar Equilibrado", "Windows sube la velocidad cuando hace falta y la baja en reposo.", $"powercfg /setactive {balanced}", false, false)));
        else if (scheme != Guid.Empty)
            found.Add(new("plan", "Energía", "ok", "Plan de energía", scheme == balanced ? "Sube la velocidad cuando hace falta y la baja en reposo." : "No limita el rendimiento. Puede gastar algo más en reposo que Equilibrado.", name, null, new("Ver opciones", "power")));
        if (Hardware.ProcessorLimit() is { } limit)
            found.Add(limit < 100
                ? new("cpuLimit", "Energía", "suggest", "El procesador tiene un tope de velocidad", "Con la PC enchufada, el plan de energía no lo deja llegar al máximo. Si lo bajaste a propósito por la temperatura o el ruido, dejalo así.", $"{limit}%",
                    new("cpuLimit", "Quitar el tope", "Cambia solo el plan de energía actual, con la PC enchufada.", "powercfg /setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX 100", false, false))
                : new("cpuLimit", "Energía", "ok", "Velocidad del procesador sin tope", "El plan de energía lo deja llegar al máximo con la PC enchufada."));
    }

    // ---- Placa de video ----

    private IReadOnlyList<GpuProgram> Graphics(List<Finding> found, IReadOnlyList<Gpu> gpus, Details info, bool laptop, bool remote)
    {
        const string category = "Placa de video";
        knownPrograms = new(StringComparer.OrdinalIgnoreCase);
        if (Number(Registry.CurrentUser, GameDvr, "HistoricalCaptureEnabled", 0) != 0)
            found.Add(new("dvr", category, "suggest", "Windows graba tus juegos todo el tiempo", "La grabación en segundo plano de Xbox Game Bar escribe en el disco sin parar mientras jugás y usa parte de la placa de video.", null,
                new("dvr", "Desactivar", "Vas a poder seguir grabando a mano con Win + Alt + R.", $@"HKCU\{GameDvr}\HistoricalCaptureEnabled = 0", false, false)));
        else found.Add(new("dvr", category, "ok", "Grabación en segundo plano apagada", "Xbox Game Bar no graba mientras jugás."));
        if (gpus.Count == 0 || gpus.All(g => g.Name.Contains("Basic", StringComparison.OrdinalIgnoreCase)))
        {
            if (!remote) found.Add(new("gpuDriver", category, "warn", "Falta el driver de la placa de video", "Windows está usando uno básico, sin aceleración. Instalá el del fabricante de tu placa.", null, null, new("Abrir Windows Update", "update")));
            return [];
        }
        var dedicated = gpus.FirstOrDefault(g => g.Dedicated);
        var integrated = gpus.FirstOrDefault(g => !g.Dedicated);
        var programs = new List<GpuProgram>();
        if (dedicated is not null && integrated is not null)
        {
            if (!laptop && !remote && integrated.Displays.Count > 0)
                found.Add(new("monitor", category, "warn", "Hay un monitor conectado a la placa integrada", $"Tenés una {dedicated.Name}, pero {(integrated.Displays.Count == 1 ? "un monitor está enchufado" : $"{integrated.Displays.Count} monitores están enchufados")} a la salida de la motherboard. Pasá el cable a la placa dedicada: los juegos van a rendir más.", integrated.Name));
            else if (!laptop && !remote && dedicated.Displays.Count > 0) found.Add(new("monitor", category, "ok", "Monitores en la placa dedicada", "Están conectados donde corresponde.", dedicated.Name));

            foreach (var group in info.GpuUse.Where(u => u.Luid == integrated.Luid.ToUpperInvariant()).GroupBy(u => u.Process))
            {
                if (PathOf(group.Key) is not { } path || path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) continue;
                long bytes = group.Sum(u => u.Bytes);
                if (bytes < 40L << 20 || path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                // Las apps de la Store se configuran por identificador, no por ruta.
                bool change = !path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
                int same = programs.FindIndex(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (same >= 0) programs[same] = programs[same] with { Memory = programs[same].Memory + bytes };
                else programs.Add(new(Path.GetFileNameWithoutExtension(path), path, bytes, change, Preference(path) == 2));
                if (change) knownPrograms.Add(path);
            }
            programs.Sort((a, b) => b.Memory.CompareTo(a.Memory));
            var saving = SavingPrograms();
            foreach (string path in saving)
            {
                knownPrograms.Add(path);
                if (!programs.Any(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) programs.Add(new(Path.GetFileNameWithoutExtension(path), path, 0, true, false));
            }
            found.Add(saving.Length > 0
                ? new("gpuUse", category, "suggest", "Hay programas forzados a usar la placa integrada", "Están configurados en Ahorro de energía. Si alguno es un juego o un programa pesado, cambialo en la lista de abajo.", $"{saving.Length}", null, new("Abrir ajustes de gráficos", "graphics"))
                : programs.Count > 0 ? new("gpuUse", category, "info", "Programas usando la placa integrada", $"Es normal para navegadores y programas livianos. Si ves un juego o un editor, podés pasarlo a la {dedicated.Name} en la lista de abajo.", $"{programs.Count}", null, new("Abrir ajustes de gráficos", "graphics"))
                : new("gpuUse", category, "ok", "Ningún programa abierto usa la placa integrada", "Para revisar un juego, abrilo y volvé a analizar."));
        }

        if (remote) found.Add(new("monitor", category, "info", "No se revisaron los monitores", "Estás conectado por escritorio remoto. Analizá sentado frente a la PC para ver a qué placa están conectados y con qué frecuencia."));
        else
        {
            var screens = Hardware.Displays();
            var slow = screens.Where(s => s.MaxHertz - s.Hertz >= 15).ToArray();
            if (slow.Length > 0)
                found.Add(new("hertz", category, "suggest", slow.Length == 1 ? "Un monitor no usa toda su frecuencia" : $"{slow.Length} monitores no usan toda su frecuencia", "Con más hercios, el movimiento se ve más fluido. Se cambia en la configuración avanzada de pantalla.",
                    string.Join(", ", slow.Select(s => $"{s.Width}×{s.Height}: {s.Hertz} de {s.MaxHertz} Hz")), null, new("Abrir pantalla avanzada", "display")));
            else if (screens.Count > 0) found.Add(new("hertz", category, "ok", "Frecuencia de los monitores", "Usan la más alta que admiten con su resolución actual.", string.Join(", ", screens.Select(s => $"{s.Hertz} Hz"))));
        }
        return programs.Take(12).ToArray();
    }

    private static string? PathOf(int id)
    {
        try { using var process = Process.GetProcessById(id); return process.MainModule?.FileName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static int Preference(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(GpuPreferences);
        return Regex.Match(key?.GetValue(path) as string ?? "", @"GpuPreference=(\d)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
    }

    private static string[] SavingPrograms()
    {
        using var key = Registry.CurrentUser.OpenSubKey(GpuPreferences);
        return key?.GetValueNames().Where(n => n.Contains('\\') && File.Exists(n) && Preference(n) == 1).ToArray() ?? [];
    }

    internal static string WithPreference(string old, int value) =>
        Regex.Replace(old, @"GpuPreference=\d+;?", "") is var rest && rest.Length > 0 && !rest.EndsWith(';') ? $"{rest};GpuPreference={value};" : $"{rest}GpuPreference={value};";

    /// <summary>Pide a Windows que abra ese programa con la placa dedicada, o vuelve a dejar que decida.</summary>
    internal void SetProgramGpu(string path, bool dedicated)
    {
        if (!knownPrograms.Contains(path)) throw new InvalidOperationException("Volvé a analizar el equipo y probá de nuevo.");
        using var key = Registry.CurrentUser.CreateSubKey(GpuPreferences);
        key.SetValue(path, WithPreference(key.GetValue(path) as string ?? "", dedicated ? 2 : 0));
    }

    // ---- Inicio ----

    private static void Startup(List<Finding> found)
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        int count = Count(Registry.CurrentUser, run, "Run") + Count(Registry.LocalMachine, run, "Run") + Count(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32")
            + Folder(Registry.CurrentUser, Environment.SpecialFolder.Startup) + Folder(Registry.LocalMachine, Environment.SpecialFolder.CommonStartup);
        bool many = count > 10;
        found.Add(new("startup", "Inicio", many ? "suggest" : "ok", "Programas que arrancan con Windows", many ? "Cada uno alarga el arranque y ocupa memoria. Desactivá los que no uses siempre." : "Es una cantidad razonable.", $"{count}", null, new("Ver la lista", "startup")));
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (up.TotalDays >= 14) found.Add(new("uptime", "Inicio", "suggest", "Hace mucho que no reiniciás", "Usá Reiniciar en lugar de Apagar: con el inicio rápido activado, apagar no reinicia Windows del todo.", $"{(int)up.TotalDays} días"));

        static bool Enabled(RegistryKey root, string group, string name)
        {
            using var key = root.OpenSubKey(approved + group);
            return key?.GetValue(name) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
        }
        static int Count(RegistryKey root, string path, string group)
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValueNames().Count(n => n.Length > 0 && Enabled(root, group, n)) ?? 0;
        }
        static int Folder(RegistryKey root, Environment.SpecialFolder folder)
        {
            string path = Environment.GetFolderPath(folder);
            return Directory.Exists(path) ? Directory.EnumerateFiles(path).Select(f => Path.GetFileName(f)!).Count(f => f != "desktop.ini" && Enabled(root, "StartupFolder", f)) : 0;
        }
    }

    // ---- Cambios ----

    private static Dictionary<string, string> ReadUndo()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(undoPath)) ?? []; }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }
    private static void WriteUndo(Dictionary<string, string> values)
    {
        Directory.CreateDirectory(WindowsTools.DataFolder);
        File.WriteAllText(undoPath, JsonSerializer.Serialize(values));
    }

    internal static async Task Apply(string id)
    {
        if (id is "fastStartup" or "trim" or "pageFile" && !WindowsTools.IsAdministrator) throw new InvalidOperationException("El cambio requiere permisos de administrador.");
        var undo = ReadUndo();
        string old = id switch
        {
            "fastStartup" => Number(Registry.LocalMachine, PowerKey, "HiberbootEnabled", 0).ToString(),
            "trim" => "1",
            "pageFile" => string.Join('\n', PagingFiles()),
            "plan" => Hardware.PowerPlan().Scheme.ToString(),
            "cpuLimit" => $"{Hardware.PowerPlan().Scheme}\n{Hardware.ProcessorLimit() ?? 100}",
            "dvr" => "1",
            _ => throw new ArgumentException("Cambio desconocido.")
        };
        // Primero se guarda cómo estaba: si algo falla a mitad de camino, se puede volver.
        undo.TryAdd(id, old);
        WriteUndo(undo);
        try { await Set(id, id switch { "fastStartup" or "trim" or "dvr" => "0", "pageFile" => Automatic, "plan" => balanced.ToString(), _ => $"{Hardware.PowerPlan().Scheme}\n100" }); }
        catch { undo.Remove(id); WriteUndo(undo); throw; }
    }

    internal static async Task Undo(string id)
    {
        var undo = ReadUndo();
        if (!undo.TryGetValue(id, out string? old)) throw new InvalidOperationException("No hay un cambio para deshacer.");
        await Set(id, old);
        undo.Remove(id);
        WriteUndo(undo);
    }

    private static async Task Set(string id, string value)
    {
        switch (id)
        {
            case "fastStartup": SetNumber(Registry.LocalMachine, PowerKey, "HiberbootEnabled", int.Parse(value)); break;
            case "dvr": SetNumber(Registry.CurrentUser, GameDvr, "HistoricalCaptureEnabled", int.Parse(value)); break;
            case "trim":
                using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "fsutil.exe"), $"behavior set DisableDeleteNotify {int.Parse(value)}") { CreateNoWindow = true, UseShellExecute = false })!)
                {
                    await process.WaitForExitAsync();
                    if (process.ExitCode != 0) throw new InvalidOperationException($"Windows no aplicó el cambio ({process.ExitCode}).");
                }
                break;
            case "pageFile":
                using (var key = Registry.LocalMachine.OpenSubKey(MemoryKey, writable: true)!)
                    key.SetValue("PagingFiles", value.Split('\n', StringSplitOptions.RemoveEmptyEntries), RegistryValueKind.MultiString);
                break;
            case "plan": Hardware.SetPowerPlan(Guid.Parse(value)); break;
            case "cpuLimit":
                string[] parts = value.Split('\n');
                Hardware.SetProcessorLimit(Guid.Parse(parts[0]), uint.Parse(parts[1]));
                break;
        }
    }

#if PRUEBA
    internal void TestProgram(string path) => knownPrograms.Add(path);
    internal static object TestRules() => new
    {
        Nvidia = new[] { "32.0.16.1692", "32.0.16.2101", "32.0.16.2114", "32.0.16.2124", "32.0.16.2135", "32.0.16.2140" }.Select(v => $"{NvidiaVersion(v)} {NvidiaRule(NvidiaVersion(v)!.Value).Status}"),
        Amd = new[] { "25.9.1", "26.10.1", "26.10.2", "26.11.1", "26.12.1", "x" }.Select(v => $"{v} {AmdRule(v)?.Status}"),
        Page = new[] { PageFileRule([], 0, false), PageFileRule([Automatic], 0.99, false), PageFileRule([@"c:\pagefile.sys 1024 1024"], 0.95, false), PageFileRule([@"d:\pagefile.sys 0 0"], 0.4, true), PageFileRule([@"c:\pagefile.sys 1 1"], 0.4, false) }.Select(r => r.Status + ": " + r.Title),
        Gpu = new[] { ("AMD Radeon(TM) Graphics", 0x1002u, 512L << 20), ("AMD Radeon RX 7800 XT", 0x1002u, 16L << 30), ("AMD Radeon RX Vega 10 Graphics", 0x1002u, 2L << 30), ("AMD Radeon 780M Graphics", 0x1002u, 4L << 30), ("AMD Radeon 780M", 0x1002u, 8L << 30), ("Intel(R) Arc(TM) B580 Graphics", 0x8086u, 12L << 30), ("Intel(R) Arc(TM) Graphics", 0x8086u, 128L << 20), ("Intel(R) UHD Graphics 770", 0x8086u, 128L << 20) }.Select(g => $"{g.Item1}: {Hardware.IsDedicated(g.Item1, g.Item2, g.Item3)}"),
        Preference = new[] { "", "GpuPreference=1;", "SwapEffectUpgradeEnable=1;GpuPreference=1;", "SwapEffectUpgradeEnable=1" }.Select(v => WithPreference(v, 2))
    };
#endif

    private static int Number(RegistryKey root, string path, string name, int missing)
    {
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name) is int value ? value : missing;
    }
    private static void SetNumber(RegistryKey root, string path, string name, int value)
    {
        using var key = root.CreateSubKey(path);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static string Size(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        return $"{bytes.ToString(i == 0 ? "0" : "0.#", System.Globalization.CultureInfo.GetCultureInfo("es-AR"))} {units[i]}";
    }
}
