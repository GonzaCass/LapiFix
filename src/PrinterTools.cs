using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace LapiFix;

internal static class PrinterTools
{
    internal static (string? Default, string[] Installed) Read()
    {
        const uint localAndConnected = 6;
        if (!EnumPrinters(localAndConnected, null, 4, IntPtr.Zero, 0, out uint bytes, out _) && Marshal.GetLastWin32Error() != 122)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (bytes == 0) return (null, []);

        IntPtr buffer = Marshal.AllocHGlobal(checked((int)bytes));
        try
        {
            if (!EnumPrinters(localAndConnected, null, 4, buffer, bytes, out _, out uint returned))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            int size = Marshal.SizeOf<PrinterInfo>();
            var names = new List<string>();
            for (int index = 0; index < returned; index++)
            {
                var entry = Marshal.PtrToStructure<PrinterInfo>(buffer + index * size);
                if (Marshal.PtrToStringUni(entry.Name) is { Length: > 0 } name) names.Add(name);
            }
            uint length = 0;
            GetDefaultPrinter(null, ref length);
            var nameBuffer = new StringBuilder((int)length);
            string? defaultName = length > 0 && GetDefaultPrinter(nameBuffer, ref length) ? nameBuffer.ToString() : null;
            return (defaultName, names.Distinct(StringComparer.CurrentCultureIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static void MakeDefault(string printer)
    {
        if (!SetDefaultPrinter(printer)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PrinterInfo
    {
        public IntPtr Name, Server;
        public uint Attributes;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumPrinters(uint flags, string? name, uint level, IntPtr buffer, uint bytes, out uint needed, out uint returned);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDefaultPrinter(StringBuilder? name, ref uint size);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDefaultPrinter(string printer);
}
