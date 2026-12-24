using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LapiFix;

/// <summary>Atiende los pedidos de la interfaz. Los mensajes entran por el hilo de la ventana.</summary>
internal sealed class Bridge : IDisposable
{
    internal static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web);
    private readonly Form owner;
    private readonly Action<string, object> send;
    private readonly string startPage;
    private readonly bool elevated = WindowsTools.IsAdministrator;
    private SystemMonitor monitor = new();
    private readonly SemaphoreSlim sampling = new(1, 1);
    private readonly Optimizer optimizer = new();
    private CancellationTokenSource? optimizeCancellation;
    private bool runningRepair;
    private bool capturing;
    private StutterCapture? capture;
    private TrafficMonitor? traffic;
    private CancellationTokenSource? trafficCancellation;
    private CancellationTokenSource? scanCancellation;
    private string? limitExecutable;
    private string? reportPath;

    internal Bridge(Form owner, string[] arguments, Action<string, object> send)
    {
        this.owner = owner;
        this.send = send;
        startPage = arguments.FirstOrDefault() switch { "--reparacion" => "repair", "--captura" => "capture", "--red" => "network", "--optimizar" => "optimize", "--bitlocker" => "bitlocker", _ => "home" };
    }

    /// <summary>Operación que impide cerrar la ventana, si hay alguna.</summary>
    internal (string Page, string Text)? Busy =>
        runningRepair ? ("repair", "Esperá a que termine la operación de Windows antes de cerrar LapiFix.") :
        capturing ? ("capture", "Detené la captura antes de cerrar LapiFix.") :
        traffic is not null ? ("network", "Detené la medición de red antes de cerrar LapiFix.") : null;

    internal async Task Handle(string message)
    {
        int id = 0;
        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            id = root.GetProperty("id").GetInt32();
            var payload = root.TryGetProperty("payload", out var value) ? value : default;
            object? data = await Run(root.GetProperty("cmd").GetString()!, payload);
            send("__lapiReceive", new { id, ok = true, data });
        }
        catch (OperationCanceledException) { Fail("Operación cancelada."); }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { Fail("Se canceló la solicitud de permisos."); }
        catch (JsonException) { Fail("El informe tiene un formato JSON inválido."); }
        catch (Exception error) { Fail(error.Message); }

        void Fail(string error) => send("__lapiReceive", new { id, ok = false, data = (object?)null, error });
    }

    private async Task<object?> Run(string command, JsonElement payload)
    {
        switch (command)
        {
            case "GetInfo": return Info();
            case "Sample": return await Sample();
            case "ResetMonitor": monitor = new SystemMonitor(); return null;
            case "Open": Links.Open(Text(payload, "target")); return null;
            case "Reveal": Links.Reveal(Text(payload, "path")); return null;
            case "RefreshIcons": SHChangeNotify(0x08000000, 0, 0, 0); return null;
            case "Elevate": Elevate(Text(payload, "page")); return null;
            case "RunRepair": return await RunRepair(payload.GetProperty("index").GetInt32());
            case "GetPrinters":
                var printers = await Task.Run(PrinterTools.Read);
                return new { printers.Default, printers.Installed };
            case "SetPrinter":
                string printer = Text(payload, "name");
                await Task.Run(() => PrinterTools.MakeDefault(printer));
                return null;
            case "CheckConnection":
                var gateway = Task.Run(NetworkTools.CheckGatewayAsync);
                var dns = Task.Run(NetworkTools.CheckDnsAsync);
                return new[] { await gateway, await dns };
            case "RunTraffic": await RunTraffic(); return null;
            case "GetTraffic": return traffic?.Snapshot();
            case "StopTraffic": if (trafficCancellation is { } source) await source.CancelAsync(); return null;
            case "PickLimitApp":
                if (OpenFile("Elegí el programa al que querés limitarle la subida", "Aplicaciones de Windows|*.exe") is { } app) limitExecutable = app;
                return limitExecutable;
#if PRUEBA
            case "TestLimitApp": limitExecutable = Text(payload, "path"); return null;
#endif
            case "SetLimit":
                return await NetworkTools.SetUploadLimit(limitExecutable ?? throw new InvalidOperationException("Elegí un programa primero."),
                    payload.GetProperty("mbps").GetUInt32());
            case "PickFolder": return PickFolder(payload.GetProperty("downloads").GetBoolean());
            case "Scan": return await Scan(payload);
            case "CancelScan": scanCancellation?.Cancel(); return null;
            case "Optimize": return await Optimize(payload.GetProperty("seconds").GetInt32());
            case "CancelOptimize": optimizeCancellation?.Cancel(); return null;
            case "ApplyFix": string fix = Text(payload, "id"); await Task.Run(() => Optimizer.Apply(fix)); return null;
            case "UndoFix": string undo = Text(payload, "id"); await Task.Run(() => Optimizer.Undo(undo)); return null;
            case "SetProgramGpu": optimizer.SetProgramGpu(Text(payload, "path"), payload.GetProperty("dedicated").GetBoolean()); return null;
            case "GetBitLocker": return await BitLocker.Read();
            case "DecryptDrive": await BitLocker.Decrypt(Text(payload, "letter")); return null;
            case "PauseDecrypt": await BitLocker.Pause(Text(payload, "letter")); return null;
            case "UnlockDrive": await BitLocker.Unlock(Text(payload, "letter"), Text(payload, "key")); return null;
#if PRUEBA
            case "TestBitLocker": BitLocker.Simulation = Text(payload, "script"); return null;
            case "TestHive": // Cambia HKCU, solo para este proceso, por un registro guardado en un archivo.
                if (RegLoadAppKey(Text(payload, "file"), out nint hive, 0xF003F, 0, 0) != 0 || RegOverridePredefKey(unchecked((nint)(int)0x80000001), hive) != 0) throw new InvalidOperationException("Sin registro de prueba.");
                return null;
            case "TestRead":
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Text(payload, "key"))) return key?.GetValue(Text(payload, "name"))?.ToString();
            case "TestRules": return Optimizer.TestRules();
            case "TestProgram": optimizer.TestProgram(Text(payload, "path")); return null;
#endif
            case "RunCapture": return await RunCapture(Text(payload, "target").Trim());
            case "StopCapture": if (capture is { } session) await session.StopAsync(); return null;
            case "LaunchEngine": return await LaunchEngine();
            case "ImportReport": return await ImportReport();
            case "SaveReport": return await SaveReport();
            case "CheckForUpdates": return await Updater.Check();
            case "InstallUpdate":
                await Updater.Install(Text(payload, "url"), payload.GetProperty("size").GetInt64(),
                    percent => Event(new { type = "update", percent }));
                return null;
            default: throw new InvalidOperationException("La interfaz pidió una función desconocida.");
        }
    }

    private object Info()
    {
        int build = Environment.OSVersion.Version.Build;
        return new
        {
            Machine = Environment.MachineName, Windows = $"{(build >= 22000 ? "Windows 11" : "Windows 10")} · {build}",
            Cores = Environment.ProcessorCount, Elevated = elevated, Page = startPage,
            CanCapture = RuntimeInformation.OSArchitecture == Architecture.X64,
            Actions = WindowsTools.Actions.Select((action, index) => new
            {
                index, action.Name, action.Description, action.ChangesSystem, action.Category, action.RequiresAdmin,
                Program = Path.GetFileName(action.Program), action.Command
            })
        };
    }

    private async Task<object> Sample()
    {
        await sampling.WaitAsync();
        try
        {
            var source = monitor;
            var sample = await Task.Run(source.Read);
            string? root = Path.GetPathRoot(Environment.SystemDirectory);
            return new
            {
                sample.Cpu, sample.Ram, sample.UsedMemory, sample.TotalMemory, sample.Download, sample.Upload, sample.Adapters, sample.Processes,
                Volumes = sample.Volumes.Select(volume => new
                {
                    volume.Root, volume.Label, volume.Total, volume.Free, volume.UsedPercent,
                    System = volume.Root.Equals(root, StringComparison.OrdinalIgnoreCase)
                })
            };
        }
        finally { sampling.Release(); }
    }

    private void Elevate(string page)
    {
        if (Busy is { } reason) throw new InvalidOperationException(reason.Text);
        string argument = page switch { "capture" => "--captura", "network" => "--red", "repair" => "--reparacion", "optimize" => "--optimizar", "bitlocker" => "--bitlocker", _ => "" };
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argument)
            { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory });
        owner.BeginInvoke(owner.Close);
    }

    private async Task<string> RunRepair(int index)
    {
        if (runningRepair) throw new InvalidOperationException("Ya hay una operación en curso.");
        var action = WindowsTools.Actions[index];
        runningRepair = true;
        try { return await Stream("repair", output => WindowsTools.RunAsync(action, output)); }
        finally { runningRepair = false; }
    }

    /// <summary>Manda la salida a la interfaz en tandas, para no saturarla con comandos muy verbosos.</summary>
    private async Task<T> Stream<T>(string type, Func<Action<string>, Task<T>> work)
    {
        var lines = new ConcurrentQueue<string>();
        using var timer = new System.Windows.Forms.Timer { Interval = 200, Enabled = true };
        timer.Tick += (_, _) => Flush();
        try { return await Task.Run(() => work(lines.Enqueue)); }
        finally { timer.Stop(); Flush(); }

        void Flush()
        {
            var text = new StringBuilder();
            while (lines.TryDequeue(out string? line)) text.Append(line).Append('\n');
            if (text.Length > 0) Event(new { type, text = text.ToString() });
        }
    }

    private async Task RunTraffic()
    {
        if (traffic is not null) throw new InvalidOperationException("La medición ya está en curso.");
        var current = new TrafficMonitor();
        using var cancellation = new CancellationTokenSource();
        trafficCancellation = cancellation;
        traffic = current;
        try { await Task.Run(() => current.Run(cancellation.Token, () => Event(new { type = "traffic" }))); }
        catch (OperationCanceledException) { /* La detuvo el usuario. */ }
        finally { traffic = null; trafficCancellation = null; }
    }

    private async Task<object> Scan(JsonElement payload)
    {
        if (scanCancellation is not null) throw new InvalidOperationException("Ya hay una búsqueda en curso.");
        string folder = Text(payload, "folder");
        var mode = Enum.Parse<StorageMode>(Text(payload, "mode"), ignoreCase: true);
        long minimum = payload.GetProperty("minimum").GetInt64();
        using var cancellation = new CancellationTokenSource();
        scanCancellation = cancellation;
        try
        {
            var result = await Task.Run(() => StorageScan.Search(folder, mode, minimum, cancellation.Token));
            return new { result.Inspected, result.Matched, Files = result.Largest };
        }
        finally { scanCancellation = null; }
    }

    private async Task<object> Optimize(int seconds)
    {
        if (optimizeCancellation is not null) throw new InvalidOperationException("Ya hay un análisis en curso.");
        using var cancellation = new CancellationTokenSource();
        optimizeCancellation = cancellation;
        try { return await optimizer.Scan(seconds, cancellation.Token); }
        finally { optimizeCancellation = null; }
    }

    private async Task<object?> RunCapture(string target)
    {
        if (capturing) throw new InvalidOperationException("Ya hay una captura en curso.");
        string? archive = null;
        if (!StutterReports.EngineIsPrepared(console: true) && (archive = ChooseArchive()) is null) return null;
        capturing = true;
        var log = new StringBuilder();
        try
        {
            return await Stream("capture", async output =>
            {
                void Record(string line) { lock (log) log.AppendLine(line); output(line); }
                using var session = StutterCapture.Start(
                    archive is null ? StutterReports.CaptureEnginePath : StutterReports.PrepareCaptureEngine(archive), target, Record);
                capture = session;
                Event(new { type = "captureStarted" });
                int code = await session.WaitAsync();
                string text;
                lock (log) text = log.ToString();
                await File.WriteAllTextAsync(session.LogPath, text);
                ImportedReport? report = File.Exists(session.ReportPath) ? StutterReports.Read(session.ReportPath) : null;
                if (report is not null) reportPath = session.ReportPath;
                return (object?)new { code, report };
            });
        }
        finally { capture = null; capturing = false; }
    }

    private async Task<bool> LaunchEngine()
    {
        string? archive = null;
        if (!StutterReports.EngineIsPrepared() && (archive = ChooseArchive()) is null) return false;
        await Task.Run(() => StutterReports.LaunchEngine(archive is null ? StutterReports.EnginePath : StutterReports.PrepareEngine(archive)));
        return true;
    }

    private string? ChooseArchive()
    {
        string sibling = Path.Combine(AppContext.BaseDirectory, StutterReports.ArchiveName);
        return File.Exists(sibling) ? sibling : OpenFile("Elegí el ZIP oficial de Stuttometer v0.16.2", "Archivo ZIP|*.zip");
    }

    private async Task<object?> ImportReport()
    {
        if (OpenFile("Abrir informe de Stuttometer", "Informes de Stuttometer|*.json;*.jsonl") is not { } path) return null;
        var report = await Task.Run(() => StutterReports.Read(path));
        reportPath = path;
        return report;
    }

    private async Task<string?> SaveReport()
    {
        string source = reportPath ?? throw new InvalidOperationException("Abrí un informe primero.");
        string extension = Path.GetExtension(source);
        using var dialog = new SaveFileDialog { Title = "Guardar copia del informe", FileName = Path.GetFileName(source),
            Filter = "Informe de Stuttometer|*" + extension, DefaultExt = extension };
        if (dialog.ShowDialog(owner) != DialogResult.OK || source.Equals(dialog.FileName, StringComparison.OrdinalIgnoreCase)) return null;
        await Task.Run(() => File.Copy(source, dialog.FileName, overwrite: true));
        return Path.GetFileName(dialog.FileName);
    }

    private string? PickFolder(bool downloads)
    {
        using var dialog = new FolderBrowserDialog { Description = "Elegí una carpeta para analizar", UseDescriptionForTitle = true };
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (downloads && Directory.Exists(path)) dialog.InitialDirectory = path;
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }

    private string? OpenFile(string title, string filter)
    {
        using var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    private void Event(object value) => send("__lapiEvent", value);
    private static string Text(JsonElement payload, string key) => payload.GetProperty(key).GetString() ?? "";

    public void Dispose()
    {
        scanCancellation?.Cancel();
        optimizeCancellation?.Cancel();
        trafficCancellation?.Cancel();
    }

#if PRUEBA
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern int RegLoadAppKey(string file, out nint key, int access, int options, int reserved);
    [DllImport("advapi32.dll")] private static extern int RegOverridePredefKey(nint key, nint replacement);
#endif
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint eventId, uint flags, nint first, nint second);
}
