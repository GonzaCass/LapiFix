using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace LapiFix;

internal sealed class StutterCapture : IDisposable
{
    private static readonly object consoleLock = new();
    private static readonly ConsoleHandler ignoreBreak = signal => signal == 1;
    internal static string Folder { get; } = Path.Combine(WindowsTools.DataFolder, "Capturas");
    private readonly Process process;
    private readonly Task<int> completion;
    internal string ReportPath { get; }
    internal string LogPath { get; }

    private StutterCapture(Process process, string directory, Action<string> output)
    {
        this.process = process;
        ReportPath = Path.Combine(directory, "sesion.jsonl");
        LogPath = Path.Combine(directory, "captura.txt");
        completion = WaitForOutput();

        async Task<int> WaitForOutput()
        {
            await Task.WhenAll(process.WaitForExitAsync(), Pump(process.StandardOutput, output),
                Pump(process.StandardError, output)).ConfigureAwait(false);
            return process.ExitCode;
        }
    }

    internal static StutterCapture Start(string executable, string target, Action<string> output)
    {
        if (!WindowsTools.IsAdministrator)
            throw new InvalidOperationException("La captura ETW requiere permisos de administrador.");
        if (target.Length > 0 && (target.StartsWith('-') || target.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Ingresá solo un nombre de ejecutable, por ejemplo juego.exe.");

        using var validated = StutterReports.LockCaptureEngine(executable);
        string directory = Path.Combine(Folder, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[] { "--session-file", Path.Combine(directory, "sesion.jsonl"),
                     "--output-dir", directory, "--max-reports", "100", "--redact", "--redact-addresses" })
            info.ArgumentList.Add(argument);
        if (target.Length > 0)
        {
            info.ArgumentList.Add("--target-process");
            info.ArgumentList.Add(target);
        }
        var process = Process.Start(info) ?? throw new InvalidOperationException("Windows no inició Stuttometer.");
        return new StutterCapture(process, directory, output);
    }

    internal Task<int> WaitAsync() => completion;

    internal async Task StopAsync()
    {
        if (completion.IsCompleted) return;
        int processId = process.Id;
        if (process.HasExited) return;
        await Task.Run(() => SignalConsole(processId)).ConfigureAwait(false);
        await completion.WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false);
    }

    internal static void SignalConsole(int processId)
    {
        lock (consoleLock)
        {
            if (!AttachConsole((uint)processId))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows no pudo conectar con la consola de Stuttometer.");
            try
            {
                uint[] participants = new uint[3];
                uint count = GetConsoleProcessList(participants, (uint)participants.Length);
                if (count != 2 || !participants.Contains((uint)processId) ||
                    !participants.Contains((uint)Environment.ProcessId))
                    throw new InvalidOperationException("La consola de captura no está aislada.");

                if (!SetConsoleCtrlHandler(ignoreBreak, true) || !GenerateConsoleCtrlEvent(1, 0))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows no pudo solicitar el cierre de la captura.");
            }
            finally
            {
                FreeConsole();
            }
        }
    }

    private static async Task Pump(StreamReader source, Action<string> output)
    {
        while (await source.ReadLineAsync().ConfigureAwait(false) is { } line)
            if (!string.IsNullOrWhiteSpace(line)) output(line);
    }

    public void Dispose() => process.Dispose();

    private delegate bool ConsoleHandler(uint signal);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GetConsoleProcessList([Out] uint[] ids, uint count);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GenerateConsoleCtrlEvent(uint signal, uint processGroup);
}
