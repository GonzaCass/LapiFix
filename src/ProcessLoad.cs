using System.ComponentModel;
using System.Diagnostics;

namespace LapiFix;

internal sealed record ProcessLoad(int Id, string Name, double? Cpu, long Memory)
{
    public string CpuLabel => Cpu is null ? "—" : $"{Cpu:0.#}%";
    public string MemoryLabel => $"{Memory / 1_048_576d:N0} MiB";
}

internal sealed class ProcessSampler
{
    private Dictionary<int, (DateTime Started, TimeSpan Cpu)> previous = new();
    private long timestamp;

    internal IReadOnlyList<ProcessLoad> Read(long now)
    {
        double elapsed = timestamp == 0 ? 0 : Stopwatch.GetElapsedTime(timestamp, now).TotalSeconds;
        timestamp = now;
        var next = new Dictionary<int, (DateTime Started, TimeSpan Cpu)>();
        var rows = new List<ProcessLoad>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id == 0) continue;
                try
                {
                    var identity = (Started: process.StartTime, Cpu: process.TotalProcessorTime);
                    double? usage = elapsed > 0 && previous.TryGetValue(process.Id, out var old) && identity.Started == old.Started
                        ? Math.Clamp(100 * (identity.Cpu - old.Cpu).TotalSeconds / (elapsed * Environment.ProcessorCount), 0, 100)
                        : null;
                    next[process.Id] = identity;
                    rows.Add(new ProcessLoad(process.Id, process.ProcessName, usage, process.WorkingSet64));
                }
                catch (Win32Exception) { /* The current user cannot inspect every process. */ }
                catch (InvalidOperationException) { /* The process exited while it was being read. */ }
            }
        }
        previous = next;
        return rows.OrderByDescending(item => item.Cpu).ThenByDescending(item => item.Memory).Take(12).ToArray();
    }
}
