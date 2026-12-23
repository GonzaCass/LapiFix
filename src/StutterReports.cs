using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace LapiFix;

internal sealed record StutterCause(string Hypothesis, string Summary, double? Confidence);

internal sealed record StutterEvent(string Source, string Process, DateTimeOffset? When, double? Duration, int? Glitches,
    IReadOnlyList<StutterCause> Causes)
{
    public string Label => string.Join("   ", new[] { When?.ToLocalTime().ToString("HH:mm:ss"), Source, Process }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
}

internal sealed record CaptureSummary(double? DurationMs, double? Frames, double? Fps, double? LowFps, double? P99);
internal sealed record ImportedReport(string FileName, int EventCount, IReadOnlyList<StutterEvent> Events, CaptureSummary? Summary);

internal static class StutterReports
{
    internal const string ArchiveName = "stuttometer-v0.16.2-windows-x64.zip";
    private const string ArchiveHash = "34DBE5CE0130618394561FBBB873AED72A535A2E79468E412190F659877836D0";
    private const string GuiName = "stuttometer_gui.exe";
    private const string GuiHash = "0CDDCC120095E3F7B9997F7A1B5248113503BF056470DE273974F41525D8F8E0";
    private const string CliName = "stuttometer.exe";
    private const string CliHash = "6035B327C90198113F54EFEDD692C524B28CAB0405D29599B328BD2907491454";
    private const int MaxEventsShown = 500;
    private const int MaxReportSize = 64 * 1024 * 1024;
    private static string EngineFolder { get; } = Path.Combine(WindowsTools.DataFolder, "Stuttometer", "0.16.2");
    internal static string EnginePath { get; } = Path.Combine(EngineFolder, GuiName);
    internal static string CaptureEnginePath { get; } = Path.Combine(EngineFolder, CliName);

    internal static bool EngineIsPrepared(bool console = false)
    {
        string path = console ? CaptureEnginePath : EnginePath;
        if (!File.Exists(path)) return false;
        try
        {
            using var executable = File.OpenRead(path);
            return Matches(executable, console ? CliHash : GuiHash);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static string PrepareEngine(string zipPath) => ExtractEngine(zipPath, console: false);

    internal static string PrepareCaptureEngine(string zipPath) => ExtractEngine(zipPath, console: true);

    private static string ExtractEngine(string zipPath, bool console)
    {
        if (RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new InvalidOperationException("Esta captura de Stuttometer requiere Windows x64. Podés importar informes en este equipo.");

        using var input = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length != 1_373_504 || !Matches(input, ArchiveHash))
            throw new InvalidDataException("El archivo no coincide con el ZIP oficial de Stuttometer v0.16.2 para Windows x64.");
        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var entry = zip.GetEntry(console ? CliName : GuiName) ?? throw new InvalidDataException("Falta el ejecutable esperado en el ZIP.");
        Directory.CreateDirectory(EngineFolder);
        string output = console ? CaptureEnginePath : EnginePath;
        if (EngineIsPrepared(console)) return output;

        string staging = Path.Combine(EngineFolder, $"{Guid.NewGuid():N}.tmp");
        try
        {
            entry.ExtractToFile(staging);
            File.Move(staging, output, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
        return output;
    }

    internal static void LaunchEngine(string executable)
    {
        using var validationLock = File.OpenRead(executable);
        if (!Matches(validationLock, GuiHash))
            throw new InvalidDataException("La copia local de Stuttometer cambió y no se puede abrir.");
        using var process = Process.Start(new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = true,
            Verb = WindowsTools.IsAdministrator ? "" : "runas"
        });
    }

    internal static FileStream LockCaptureEngine(string executable)
    {
        var file = File.OpenRead(executable);
        if (Matches(file, CliHash)) return file;
        file.Dispose();
        throw new InvalidDataException("La copia local del motor de captura cambió.");
    }

    internal static ImportedReport Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxReportSize)
            throw new InvalidDataException("El informe supera el límite de 64 MiB.");

        var recent = new Queue<StutterEvent>();
        int total = 0;
        CaptureSummary? summary = null;
        if (Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            bool endsInNewline = false;
            if (stream.Length > 0)
            {
                stream.Position = stream.Length - 1;
                endsInNewline = stream.ReadByte() is '\n' or '\r';
                stream.Position = 0;
            }
            using var reader = new StreamReader(stream);
            bool recognized = false;
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                JsonDocument document;
                try { document = JsonDocument.Parse(line); }
                catch (JsonException) when (recognized && !endsInNewline && reader.EndOfStream) { break; }
                using (document)
                {
                    var root = document.RootElement;
                    if (Value(root, "type") == "header" && Value(root, "bundle_schema") is not null)
                        recognized = true;
                    else if (Value(root, "type") == "report")
                    {
                        recognized = true;
                        Add(Property(root, "report"));
                    }
                    else if (Value(root, "type") == "summary")
                    {
                        var statistics = Property(root, "summary");
                        summary = ReadSummary(statistics.ValueKind == JsonValueKind.Object ? statistics : root);
                    }
                }
            }
            if (!recognized) throw new InvalidDataException("El archivo no contiene una sesión de Stuttometer reconocible.");
        }
        else
        {
            if (stream.ReadByte() != 0xEF || stream.ReadByte() != 0xBB || stream.ReadByte() != 0xBF)
                stream.Position = 0;
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            var reports = Property(root, "reports");
            if (Value(root, "session_schema") is not null && reports.ValueKind == JsonValueKind.Array)
            {
                foreach (var report in reports.EnumerateArray()) Add(report);
                summary = ReadSummary(Property(root, "benchmark_summary"));
            }
            else
                Add(root);
        }
        return new ImportedReport(Path.GetFileName(path), total, recent.Reverse().ToArray(), summary);

        void Add(JsonElement report)
        {
            var trigger = Property(report, "trigger");
            string? source = Value(trigger, "source");
            if (string.IsNullOrWhiteSpace(source) || Value(report, "schema_version") is null)
                throw new InvalidDataException("El archivo no contiene un informe de Stuttometer con esquema y evento válidos.");

            DateTimeOffset? when = DateTimeOffset.TryParse(Value(report, "timestamp_utc"),
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var value)
                ? value : null;
            var diagnoses = Property(report, "diagnoses");
            StutterCause[] causes = diagnoses.ValueKind == JsonValueKind.Array
                ? diagnoses.EnumerateArray().Take(10).Select(item => new StutterCause(
                    Value(item, "hypothesis") ?? "Hipótesis", Value(item, "summary") ?? "", Number(item, "confidence"))).ToArray()
                : [];
            var glitches = Property(trigger, "glitch_count");
            int? count = glitches.ValueKind == JsonValueKind.Number && glitches.TryGetInt32(out int n) ? n : null;
            recent.Enqueue(new StutterEvent(source, Value(trigger, "target_process") ?? "", when, Number(trigger, "duration_ms"), count, causes));
            if (recent.Count > MaxEventsShown) recent.Dequeue();
            total++;
        }
    }

    private static bool Matches(Stream stream, string expected) =>
        Convert.ToHexString(SHA256.HashData(stream)).Equals(expected, StringComparison.Ordinal);

    private static CaptureSummary? ReadSummary(JsonElement summary)
    {
        if (summary.ValueKind != JsonValueKind.Object) return null;
        var times = Property(summary, "frametimes");
        return new CaptureSummary(Number(summary, "duration_ms"), Number(summary, "total_frames"),
            Number(times, "avg_fps"), Number(times, "low_1pct_fps"), Number(times, "p99_frametime_ms"));
    }

    private static JsonElement Property(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var property) ? property : default;

    private static string? Value(JsonElement item, string key) =>
        Property(item, key) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    private static double? Number(JsonElement item, string key) =>
        Property(item, key) is { ValueKind: JsonValueKind.Number } number && number.TryGetDouble(out double value) && double.IsFinite(value)
            ? value : null;
}
