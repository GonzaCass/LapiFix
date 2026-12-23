using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LapiFix;

internal sealed record Gpu(string Name, string Luid, bool Dedicated, long Memory, IReadOnlyList<string> Displays);
internal sealed record Display(string Device, int Width, int Height, int Hertz, int MaxHertz);
internal sealed record DiskCounter(int Number, long Written, bool? Rotates);
internal sealed record ProcessWrites(int Id, string Name, long Written, long Started);

/// <summary>Lecturas directas a Windows. Ninguna cambia nada ni necesita permisos de administrador.</summary>
internal static unsafe class Hardware
{
    /// <summary>Placas de video en uso, con las pantallas conectadas a cada una.</summary>
    internal static IReadOnlyList<Gpu> Gpus()
    {
        var result = new List<Gpu>();
        Guid id = new("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref id, out nint factory) < 0) return result;
        try
        {
            for (uint i = 0; ; i++)
            {
                nint adapter;
                if (((delegate* unmanaged<nint, uint, nint*, int>)Method(factory, 12))(factory, i, &adapter) < 0) break;
                try
                {
                    AdapterDescription d;
                    if (((delegate* unmanaged<nint, AdapterDescription*, int>)Method(adapter, 10))(adapter, &d) < 0 || (d.Flags & 2) != 0) continue;
                    var displays = new List<string>();
                    for (uint o = 0; ; o++)
                    {
                        nint output;
                        if (((delegate* unmanaged<nint, uint, nint*, int>)Method(adapter, 7))(adapter, o, &output) < 0) break;
                        OutputDescription screen;
                        if (((delegate* unmanaged<nint, OutputDescription*, int>)Method(output, 7))(output, &screen) >= 0 && screen.Attached != 0) displays.Add(new string(screen.Name));
                        Marshal.Release(output);
                    }
                    string name = new string(d.Name).Trim();
                    result.Add(new Gpu(name, $"0x{d.LuidHigh:X8}_0x{d.LuidLow:X8}", IsDedicated(name, d.Vendor, (long)d.VideoMemory), (long)d.VideoMemory, displays));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return result;
    }

    internal static bool IsDedicated(string name, uint vendor, long memory)
    {
        bool Has(string text) => name.Contains(text, StringComparison.OrdinalIgnoreCase);
        return vendor switch
        {
            0x10DE => true,
            // "Radeon RX Vega 10 Graphics" y "Radeon(TM) Graphics" son integradas; las dedicadas no terminan en "Graphics".
            0x1002 or 0x1022 => !name.EndsWith("Graphics", StringComparison.OrdinalIgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(name, @"\b\d{3}M\b")
                && (Has("RX ") || Has("Radeon Pro") || Has("Radeon VII") || memory > 3L << 30),
            0x8086 => System.Text.RegularExpressions.Regex.IsMatch(name, @"Arc.*\b[AB]\d{2,3}M?\b") && memory > 2L << 30,
            _ => memory > 3L << 30
        };
    }

    /// <summary>Pantallas activas y la mayor frecuencia que admiten con la resolución actual.</summary>
    internal static IReadOnlyList<Display> Displays()
    {
        var result = new List<Display>();
        foreach (var screen in Screen.AllScreens)
        {
            var now = new DisplayMode { Size = (ushort)sizeof(DisplayMode) };
            if (!EnumDisplaySettings(screen.DeviceName, -1, &now)) continue;
            uint best = now.Frequency;
            var mode = new DisplayMode { Size = (ushort)sizeof(DisplayMode) };
            for (int i = 0; EnumDisplaySettings(screen.DeviceName, i, &mode); i++)
                if (mode.Width == now.Width && mode.Height == now.Height && mode.Bits == now.Bits && mode.Frequency > best) best = mode.Frequency;
            result.Add(new Display(screen.DeviceName, (int)now.Width, (int)now.Height, (int)now.Frequency, (int)best));
        }
        return result;
    }

    /// <summary>Bytes escritos en cada disco desde que arrancó Windows.</summary>
    internal static IReadOnlyList<DiskCounter> Disks()
    {
        var result = new List<DiskCounter>();
        byte* data = stackalloc byte[128];
        uint* query = stackalloc uint[3] { 7, 0, 0 }; // Consulta si el disco tiene partes que giran.
        for (int i = 0; i < 32; i++)
        {
            nint disk = OpenDevice($@"\\.\PhysicalDrive{i}");
            if (disk == -1) continue;
            try
            {
                if (!DeviceIoControl(disk, 0x70020, null, 0, data, 128, out _, 0)) continue;
                long written = *(long*)(data + 8);
                bool? rotates = DeviceIoControl(disk, 0x2D1400, query, 12, data, 128, out _, 0) ? data[8] != 0 : null;
                result.Add(new DiskCounter(i, written, rotates));
            }
            finally { CloseHandle(disk); }
        }
        return result;
    }

    /// <summary>Número de disco físico donde está una unidad como "C:", o -1.</summary>
    internal static int DiskOf(string drive)
    {
        nint volume = OpenDevice($@"\\.\{drive[..2]}");
        if (volume == -1) return -1;
        try
        {
            uint* number = stackalloc uint[3];
            return DeviceIoControl(volume, 0x2D1080, null, 0, number, 12, out _, 0) ? (int)number[1] : -1;
        }
        finally { CloseHandle(volume); }
    }

    /// <summary>Bytes escritos por cada proceso, incluidos los servicios del sistema.</summary>
    internal static IReadOnlyList<ProcessWrites> Writes()
    {
        if (!Environment.Is64BitProcess) return [];
        int size = 1 << 20;
        while (true)
        {
            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQuerySystemInformation(5, buffer, size, out int needed);
                if (status == unchecked((int)0xC0000004)) { size = needed + (1 << 16); continue; }
                if (status < 0) return [];
                var result = new List<ProcessWrites>();
                byte* entry = (byte*)buffer;
                while (true)
                {
                    int length = *(ushort*)(entry + 56);
                    string name = length > 0 ? new string(*(char**)(entry + 64), 0, length / 2) : "System";
                    result.Add(new ProcessWrites((int)*(nint*)(entry + 80), name, *(long*)(entry + 240), *(long*)(entry + 32)));
                    uint next = *(uint*)entry;
                    if (next == 0) return result;
                    entry += next;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    internal static (Guid Scheme, string Name) PowerPlan()
    {
        if (PowerGetActiveScheme(0, out nint pointer) != 0) return (Guid.Empty, "");
        Guid scheme = *(Guid*)pointer;
        LocalFree(pointer);
        uint size = 512;
        char* name = stackalloc char[256];
        return (scheme, PowerReadFriendlyName(0, &scheme, null, null, name, ref size) == 0 ? new string(name) : "");
    }
    internal static void SetPowerPlan(Guid scheme) => Check(PowerSetActiveScheme(0, &scheme));

    private static readonly Guid processor = new("54533251-82be-4824-96c1-47b60b740d00"), maximum = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
    /// <summary>Tope de velocidad del procesador con corriente, en porcentaje.</summary>
    internal static uint? ProcessorLimit()
    {
        Guid scheme = PowerPlan().Scheme, group = processor, setting = maximum;
        return PowerReadACValueIndex(0, &scheme, &group, &setting, out uint value) == 0 ? value : null;
    }
    internal static void SetProcessorLimit(Guid scheme, uint value)
    {
        Guid group = processor, setting = maximum;
        Check(PowerWriteACValueIndex(0, &scheme, &group, &setting, value));
        // Windows toma el valor nuevo al volver a activar el plan.
        if (PowerPlan().Scheme == scheme) SetPowerPlan(scheme);
    }

    /// <summary>Memoria comprometida: el máximo alcanzado y el tope actual, contando el archivo de paginación.</summary>
    internal static (long Peak, long Limit, long Physical) Commit()
    {
        var info = new PerformanceInformation { Size = (uint)sizeof(PerformanceInformation) };
        return GetPerformanceInfo(ref info, info.Size) ? ((long)info.CommitPeak * info.PageSize, (long)info.CommitLimit * info.PageSize, (long)info.PhysicalTotal * info.PageSize) : default;
    }

    private static void Check(uint error) { if (error != 0) throw new System.ComponentModel.Win32Exception((int)error); }
    private static nint OpenDevice(string path) => CreateFile(path, 0, 3, 0, 3, 0, 0);
    private static void* Method(nint instance, int index) => (*(void***)instance)[index];

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription
    {
        public fixed char Name[128];
        public uint Vendor, Device, SubSystem, Revision;
        public nuint VideoMemory, SystemMemory, SharedMemory;
        public uint LuidLow; public int LuidHigh; public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDescription { public fixed char Name[32]; public fixed int Area[4]; public int Attached; public int Rotation; public nint Monitor; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayMode
    {
        public fixed char Device[32];
        public ushort SpecVersion, DriverVersion, Size, Extra;
        public uint Fields;
        public fixed byte Position[16];
        public fixed short Color[5];
        public fixed char Form[32];
        public ushort LogPixels;
        public uint Bits, Width, Height, Flags, Frequency;
        public fixed uint Rest[8];
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged;
        public nint PageSize;
        public uint Handles, Processes, Threads;
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out nint factory);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")] private static extern bool EnumDisplaySettings(string device, int mode, DisplayMode* result);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")] private static extern nint CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll")] private static extern bool DeviceIoControl(nint device, uint code, void* input, int inputSize, void* output, int outputSize, out int returned, nint overlapped);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint pointer);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int kind, nint buffer, int size, out int needed);
    [DllImport("psapi.dll")] private static extern bool GetPerformanceInfo(ref PerformanceInformation info, uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(nint root, Guid* scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(nint root, Guid* scheme, Guid* group, Guid* setting, char* buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(nint root, Guid* scheme, Guid* group, Guid* setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(nint root, Guid* scheme, Guid* group, Guid* setting, uint value);
}
