using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace LapiFix;

internal static class NetworkTools
{
    internal static async Task<string> CheckGatewayAsync()
    {
        try
        {
            var gateway = NetworkInterface.GetAllNetworkInterfaces()
                .Where(item => item.OperationalStatus == OperationalStatus.Up && item.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(item => item.GetIPProperties().GatewayAddresses.Select(address => address.Address))
                .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !address.Equals(IPAddress.Any));
            if (gateway is null) return "Sin puerta de enlace IPv4 disponible";
            using var ping = new Ping();
            var result = await ping.SendPingAsync(gateway, 2000).ConfigureAwait(false);
            return result.Status == IPStatus.Success
                ? $"{gateway} respondió en {result.RoundtripTime} ms"
                : $"{gateway} no respondió por ICMP";
        }
        catch (Exception error) when (error is NetworkInformationException or PingException or SocketException)
        {
            return "La prueba de la puerta de enlace no está disponible";
        }
    }

    internal static async Task<string> CheckDnsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        long started = Stopwatch.GetTimestamp();
        try
        {
            var addresses = await Dns.GetHostAddressesAsync("www.microsoft.com", timeout.Token).ConfigureAwait(false);
            return addresses.Length > 0 ? $"DNS resolvió www.microsoft.com en {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"
                : "DNS no devolvió direcciones para www.microsoft.com";
        }
        catch (SocketException) { return "DNS no pudo resolver www.microsoft.com"; }
        catch (OperationCanceledException) { return "DNS no respondió en cinco segundos"; }
    }

    /// <summary>Aplica un límite de subida al ejecutable. Con cero lo quita.</summary>
    internal static async Task<string> SetUploadLimit(string executable, uint mbps)
    {
        if (mbps > 1000) throw new ArgumentException("Ingresá un límite entero entre 1 y 1000 Mb/s.");
        var result = await WindowsTools.RunPowerShellAsync(QosCommand, new Dictionary<string, string>
        {
            ["LAPIFIX_QOS_NAME"] = "LapiFix-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(executable.ToUpperInvariant())))[..24],
            ["LAPIFIX_QOS_APP"] = executable,
            ["LAPIFIX_QOS_BITS"] = (mbps * 1_000_000UL).ToString(CultureInfo.InvariantCulture)
        }).ConfigureAwait(false);
        return result.Code == 0 ? result.Output.Trim() : throw new InvalidOperationException($"Windows rechazó el cambio: {result.Error.Trim()}");
    }

    private const string QosCommand = """
        $ErrorActionPreference = 'Stop'
        $existing = Get-NetQosPolicy -PolicyStore ActiveStore | Where-Object Name -eq $env:LAPIFIX_QOS_NAME
        if ([uint64]$env:LAPIFIX_QOS_BITS -eq 0) {
            if ($existing) { Remove-NetQosPolicy -PolicyStore ActiveStore -Name $env:LAPIFIX_QOS_NAME -Confirm:$false }
            'La aplicación ya no tiene un límite de LapiFix.'
        } else {
            if ($existing) {
                Set-NetQosPolicy -PolicyStore ActiveStore -Name $env:LAPIFIX_QOS_NAME -ThrottleRateActionBitsPerSecond ([uint64]$env:LAPIFIX_QOS_BITS)
            } else {
                New-NetQosPolicy -PolicyStore ActiveStore -Name $env:LAPIFIX_QOS_NAME -AppPathNameMatchCondition $env:LAPIFIX_QOS_APP -ThrottleRateActionBitsPerSecond ([uint64]$env:LAPIFIX_QOS_BITS) | Out-Null
            }
            'Límite de subida activo hasta el próximo reinicio.'
        }
        """;
}
