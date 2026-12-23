using System.Diagnostics;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace LapiFix;

internal sealed record TrafficRow(int Pid, string Name, double DownRate, double UpRate, long TotalDown, long TotalUp);

internal sealed class TrafficMonitor
{
    private readonly object gate = new();
    private readonly Dictionary<int, Counter> counters = new();
    private long lastSample = Stopwatch.GetTimestamp();

    internal void Run(CancellationToken cancellation, Action running)
    {
        if (!WindowsTools.IsAdministrator)
            throw new InvalidOperationException("El monitoreo por proceso requiere permisos de administrador.");
        cancellation.ThrowIfCancellationRequested();
        using var session = new TraceEventSession($"LapiFix-Red-{Guid.NewGuid():N}") { StopOnDispose = true };
        // Tiene que ir antes de leer session.Source, que ya da por iniciada la sesión.
        session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.Process);
        var source = session.Source;
        var kernel = source.Kernel;
        kernel.TcpIpSend += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: false);
        kernel.TcpIpRecv += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: true);
        kernel.TcpIpSendIPV6 += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: false);
        kernel.TcpIpRecvIPV6 += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: true);
        kernel.UdpIpSend += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: false);
        kernel.UdpIpRecv += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: true);
        kernel.UdpIpSendIPV6 += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: false);
        kernel.UdpIpRecvIPV6 += e => Count(e.ProcessID, e.ProcessName, e.size, inbound: true);
        kernel.ProcessStart += e => { lock (gate) counters.Remove(e.ProcessID); };
        using var stop = cancellation.Register(() => session.Stop());
        running();
        source.Process();
        cancellation.ThrowIfCancellationRequested();
    }

    internal TrafficRow[] Snapshot()
    {
        lock (gate)
        {
            long now = Stopwatch.GetTimestamp();
            double seconds = Math.Max(0.001, Stopwatch.GetElapsedTime(lastSample, now).TotalSeconds);
            lastSample = now;
            var rows = new List<TrafficRow>(counters.Count);
            foreach (var (pid, counter) in counters)
            {
                rows.Add(new TrafficRow(pid, counter.Name, counter.Down / seconds, counter.Up / seconds,
                    counter.TotalDown, counter.TotalUp));
                counter.Down = 0;
                counter.Up = 0;
            }
            return rows.OrderByDescending(row => row.DownRate + row.UpRate)
                .ThenByDescending(row => row.TotalDown + row.TotalUp).Take(75).ToArray();
        }
    }

    private void Count(int process, string name, int bytes, bool inbound)
    {
        if (process <= 0 || bytes <= 0) return;
        lock (gate)
        {
            if (!counters.TryGetValue(process, out var counter))
            {
                counter = new Counter();
                counters.Add(process, counter);
            }
            if (!string.IsNullOrWhiteSpace(name)) counter.Name = name;
            if (inbound)
            {
                counter.Down += bytes;
                counter.TotalDown += bytes;
            }
            else
            {
                counter.Up += bytes;
                counter.TotalUp += bytes;
            }
        }
    }

    private sealed class Counter
    {
        internal string Name = "Proceso";
        internal long Down, Up, TotalDown, TotalUp;
    }
}
