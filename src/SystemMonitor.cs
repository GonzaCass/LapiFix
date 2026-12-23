using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace LapiFix;

internal sealed record Volume(string Root, string Label, ulong Total, ulong Free)
{
    public double UsedPercent => Total == 0 ? 0 : 100d * (Total - Free) / Total;
}

internal sealed record Adapter(string Name, string Address, string Gateway, string Dns);

internal sealed record SystemSample(
    long Timestamp, DateTime LocalTime, double? Cpu, double? Ram,
    ulong UsedMemory, ulong TotalMemory, double? Download, double? Upload,
    IReadOnlyList<Volume> Volumes, IReadOnlyList<Adapter> Adapters, IReadOnlyList<ProcessLoad> Processes);

internal sealed class SystemMonitor
{
    private (ulong Idle, ulong Kernel, ulong User)? previousCpu;
    private Dictionary<string, (long Down, long Up)> networkCounters = new();
    private long lastTimestamp;
    private IReadOnlyList<Volume> volumes = [];
    private IReadOnlyList<Adapter> adapters = [];
    private long inventoryTimestamp;
    private readonly ProcessSampler processSampler = new();
    private IReadOnlyList<ProcessLoad> processes = [];
    private long processesTimestamp;

    public SystemSample Read()
    {
        long now = Stopwatch.GetTimestamp();
        bool inventoryDue = inventoryTimestamp == 0 || Stopwatch.GetElapsedTime(inventoryTimestamp, now).TotalSeconds >= 8;
        var counters = ReadNetwork(inventoryDue, out var addresses);
        var rates = NetworkRates(counters, now);
        if (inventoryDue)
        {
            volumes = ReadVolumes();
            adapters = addresses.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            inventoryTimestamp = now;
        }
        if (processesTimestamp == 0 || Stopwatch.GetElapsedTime(processesTimestamp, now).TotalSeconds >= 4)
        {
            processes = processSampler.Read(now);
            processesTimestamp = now;
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        bool hasMemory = GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0;
        ulong used = hasMemory ? memory.TotalPhysical - Math.Min(memory.TotalPhysical, memory.AvailablePhysical) : 0;
        return new SystemSample(now, DateTime.Now, CpuPercent(), hasMemory ? 100d * used / memory.TotalPhysical : null,
            used, hasMemory ? memory.TotalPhysical : 0, rates.Down, rates.Up, volumes, adapters, processes);
    }

    private double? CpuPercent()
    {
        if (!GetSystemTimes(out NativeTime idle, out NativeTime kernel, out NativeTime user))
        {
            previousCpu = null;
            return null;
        }

        var current = (Idle: idle.Ticks, Kernel: kernel.Ticks, User: user.Ticks);
        var previous = previousCpu;
        previousCpu = current;
        if (previous is not { } old || current.Idle < old.Idle || current.Kernel < old.Kernel || current.User < old.User)
            return null;

        ulong total = (current.Kernel - old.Kernel) + (current.User - old.User);
        return total == 0 ? null : 100d * (total - Math.Min(total, current.Idle - old.Idle)) / total;
    }

    private (double? Down, double? Up) NetworkRates(Dictionary<string, (long Down, long Up)> next, long now)
    {
        double down = 0;
        double up = 0;
        bool comparable = false;
        foreach (var (id, bytes) in next)
        {
            if (!networkCounters.TryGetValue(id, out var old) || bytes.Down < old.Down || bytes.Up < old.Up)
                continue;
            comparable = true;
            down += bytes.Down - old.Down;
            up += bytes.Up - old.Up;
        }

        double seconds = lastTimestamp == 0 ? 0 : Stopwatch.GetElapsedTime(lastTimestamp, now).TotalSeconds;
        lastTimestamp = now;
        networkCounters = next;
        return comparable && seconds > 0 ? (down / seconds, up / seconds) : (null, null);
    }

    private static Dictionary<string, (long Down, long Up)> ReadNetwork(bool includeAddresses, out List<Adapter> addresses)
    {
        var result = new Dictionary<string, (long Down, long Up)>();
        addresses = [];
        NetworkInterface[] interfaces;
        try { interfaces = NetworkInterface.GetAllNetworkInterfaces(); }
        catch (NetworkInformationException) { return result; }

        foreach (var adapter in interfaces)
        {
            if (adapter.OperationalStatus != OperationalStatus.Up || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            try
            {
                if (includeAddresses)
                {
                    var ip = adapter.GetIPProperties();
                    var unicast = ip.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                        ?? ip.UnicastAddresses.FirstOrDefault();
                    addresses.Add(new Adapter(adapter.Name, unicast?.Address.ToString() ?? "Sin IP",
                        ip.GatewayAddresses.FirstOrDefault()?.Address.ToString() ?? "—",
                        string.Join(", ", ip.DnsAddresses.Select(address => address.ToString()))));
                }

                var statistics = adapter.GetIPStatistics();
                result[adapter.Id] = (statistics.BytesReceived, statistics.BytesSent);
            }
            catch (NetworkInformationException) { /* An adapter can disappear between reads. */ }
        }
        return result;
    }

    private static IReadOnlyList<Volume> ReadVolumes()
    {
        var result = new List<Volume>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady || drive.TotalSize <= 0)
                    continue;
                ulong total = (ulong)drive.TotalSize;
                ulong free = (ulong)Math.Clamp(drive.TotalFreeSpace, 0, (long)total);
                result.Add(new Volume(drive.Name, drive.VolumeLabel, total, free));
            }
            catch (IOException) { /* A volume can disappear between reads. */ }
            catch (UnauthorizedAccessException) { /* This volume is unavailable to the current user. */ }
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeTime
    {
        public uint Low;
        public uint High;
        public readonly ulong Ticks => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out NativeTime idle, out NativeTime kernel, out NativeTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
