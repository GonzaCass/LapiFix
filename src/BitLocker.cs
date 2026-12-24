using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LapiFix;

/// <summary>State: off, on, suspended, encrypting, decrypting, paused, locked o unknown. Percent: cuánto queda cifrado.</summary>
internal sealed record EncryptedDrive(string Letter, string Label, long Total, bool System, bool Removable, string State, int? Percent);

/// <summary>Muestra y quita el cifrado BitLocker con la interfaz de Windows. No guarda ni registra las claves.</summary>
internal static class BitLocker
{
    private static readonly string systemDrive = Path.GetPathRoot(Environment.SystemDirectory)![..2];
#if PRUEBA
    /// <summary>Discos inventados: funciones de PowerShell que reemplazan a las de Windows.</summary>
    internal static string? Simulation;
#endif

    private const string Find = """
        $all = @(Get-CimInstance -Namespace root/cimv2/Security/MicrosoftVolumeEncryption -ClassName Win32_EncryptableVolume)
        function Ask($v, $method, $values = @{}) { Invoke-CimMethod -InputObject $v -MethodName $method -Arguments $values }
        function Do-It($v, $method, $values = @{}) { $r = Ask $v $method $values; if ($r.ReturnValue -ne 0) { 'ERROR:{0:X8}' -f [uint32]$r.ReturnValue; exit } }

        """;

    internal static async Task<IReadOnlyList<EncryptedDrive>> Read()
    {
        Dictionary<string, (string State, int? Percent)> states = Admin ? await Detailed() : await Task.Run(Basic);
        var drives = new List<EncryptedDrive>();
        foreach (var (letter, (state, percent)) in states.OrderBy(s => s.Key))
        {
            string label = "";
            long total = 0;
            bool removable = false;
            try
            {
                var drive = new DriveInfo(letter);
                removable = drive.DriveType == DriveType.Removable;
                if (drive.IsReady) (label, total) = (drive.VolumeLabel, drive.TotalSize);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* Bloqueado: Windows no deja leer su nombre. */ }
            drives.Add(new(letter, label, total, letter.Equals(systemDrive, StringComparison.OrdinalIgnoreCase), removable, state, percent));
        }
        return drives;
    }

    private static bool Admin =>
#if PRUEBA
        Simulation is not null ||
#endif
        WindowsTools.IsAdministrator;

    /// <summary>Sin administrador Windows no da el porcentaje, pero el Explorador sí sabe qué discos están cifrados.</summary>
    private static Dictionary<string, (string, int?)> Basic()
    {
        var found = new Dictionary<string, (string, int?)>();
        dynamic? shell = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!);
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable))
            {
                object? value = null;
                try { value = shell!.NameSpace(drive.Name)?.Self.ExtendedProperty("System.Volume.BitLockerProtection"); }
                catch (Exception error) when (error is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { /* Sin dato para esta unidad. */ }
                // Sin valor o cero: unidades virtuales o lectores vacíos, que BitLocker no maneja.
                if (value is not null && Convert.ToInt32(value) is > 0 and var number) found[drive.Name[..2]] = (StateOf(number), null);
            }
        }
        finally { if (shell is not null) Marshal.FinalReleaseComObject(shell); }
        return found;
    }

    internal static string StateOf(int explorer) => explorer switch
    {
        2 => "off", 1 => "on", 3 => "encrypting", 4 => "decrypting", 5 => "suspended", 6 => "locked", _ => "unknown"
    };

    private static async Task<Dictionary<string, (string, int?)>> Detailed()
    {
        string output = await Run(Find + """
            foreach ($v in $all) {
                if (-not $v.DriveLetter) { continue }
                $c = Ask $v GetConversionStatus
                $locked = (Ask $v GetLockStatus).LockStatus -eq 1
                '{0}|{1}|{2}|{3}|{4}|{5}' -f $v.DriveLetter, [int]$locked, [int64]$c.ReturnValue, [int]$c.ConversionStatus, [int]$c.EncryptionPercentage, [int]$v.ProtectionStatus
            }
            """);
        var found = new Dictionary<string, (string, int?)>();
        foreach (string line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] p = line.Split('|');
            if (p.Length != 6) continue;
            int percent = int.Parse(p[4]);
            found[p[0]] = p[1] == "1" ? ("locked", null) : p[2] != "0" ? ("unknown", null) : p[3] switch
            {
                "0" => ("off", null),
                "1" => (p[5] == "1" ? "on" : "suspended", 100),
                "2" or "4" => ("encrypting", percent),
                "3" => ("decrypting", percent),
                "5" => ("paused", percent),
                _ => ("unknown", null)
            };
        }
        return found;
    }

    /// <summary>Empieza a descifrar, o sigue si estaba en pausa. Windows continúa solo, aunque se cierre LapiFix o se reinicie la PC.</summary>
    internal static Task Decrypt(string letter) => Change(letter, """
        $c = Ask $v GetConversionStatus
        if ($c.ReturnValue -ne 0) { 'ERROR:{0:X8}' -f [uint32]$c.ReturnValue; exit }
        if ($c.ConversionStatus -in 0, 3) { 'OK'; exit }
        if ($c.ConversionStatus -eq 5) { Do-It $v ResumeConversion; 'OK'; exit }
        # El disco de Windows guarda las llaves que abren solos a los demás: se borran recién cuando ninguno las necesita.
        if ($v.DriveLetter -eq $env:SystemDrive -and (Ask $v IsAutoUnlockKeyStored).IsAutoUnlockKeyStored) {
            foreach ($o in $all) {
                if ($o.DeviceID -eq $v.DeviceID) { continue }
                $s = Ask $o GetConversionStatus
                if ((Ask $o GetLockStatus).LockStatus -eq 1 -or $s.ReturnValue -ne 0 -or $s.ConversionStatus -ne 0) { 'OTROS'; exit }
            }
            Do-It $v ClearAllAutoUnlockKeys
        }
        Do-It $v Decrypt
        'OK'
        """);

    internal static Task Pause(string letter) => Change(letter, "Do-It $v PauseConversion; 'OK'");

    /// <summary>Abre un disco bloqueado con la contraseña o la clave de recuperación del usuario.</summary>
    internal static Task Unlock(string letter, string key)
    {
        string digits = Regex.Replace(key, "[\\s-]", "");
        bool recovery = Regex.IsMatch(digits, "^[0-9]{48}$");
        if (recovery) key = string.Join('-', digits.Chunk(6).Select(c => new string(c)));
        if (key.Length == 0) throw new InvalidOperationException("Escribí la contraseña o la clave de recuperación.");
        return Change(letter, recovery
            ? "Do-It $v UnlockWithNumericalPassword @{ NumericalPassword = $env:LAPIFIX_KEY }; 'OK'"
            : "Do-It $v UnlockWithPassphrase @{ Passphrase = $env:LAPIFIX_KEY }; 'OK'", key);
    }

    private static async Task Change(string letter, string script, string? key = null)
    {
        if (!Admin) throw new InvalidOperationException("Hacen falta permisos de administrador.");
        if (!Regex.IsMatch(letter, "^[A-Z]:$")) throw new ArgumentException("La unidad no es válida.");
        var values = new Dictionary<string, string> { ["LAPIFIX_DRIVE"] = letter };
        if (key is not null) values["LAPIFIX_KEY"] = key;
        string output = (await Run(Find + """
            $v = $all | Where-Object DriveLetter -eq $env:LAPIFIX_DRIVE | Select-Object -First 1
            if (-not $v) { 'FALTA'; exit }

            """ + script, values)).Trim();
        if (output == "OK") return;
        throw new InvalidOperationException(output switch
        {
            "FALTA" => $"Windows ya no encuentra la unidad {letter}",
            "OTROS" => $"Primero quitá BitLocker de los demás discos y esperá a que terminen. {letter} guarda las llaves que los abren automáticamente, y sin ellas te pedirían la contraseña o la clave de recuperación.",
            "ERROR:80310000" => $"{letter} está bloqueado. Desbloquealo primero con tu clave.",
            "ERROR:80310027" => "La clave no es correcta para este disco.",
            "ERROR:80310008" => $"{letter} ya no tiene BitLocker.",
            "ERROR:80310033" => "Este disco no tiene ese tipo de clave.",
            "ERROR:80310035" => "La clave de recuperación tiene algún número mal copiado.",
            _ => $"Windows no pudo hacerlo ({output.Replace("ERROR:", "0x")}). El disco quedó como estaba."
        });
    }

    private static async Task<string> Run(string script, IReadOnlyDictionary<string, string>? values = null)
    {
#if PRUEBA
        script = Simulation + "\n" + script;
#endif
        var (code, output, _) = await WindowsTools.RunPowerShellAsync(script, values);
        return code == 0 ? output : throw new InvalidOperationException("Windows no respondió la consulta de BitLocker. Puede que esta edición no lo incluya.");
    }

    /// <summary>La pantalla de Windows para volver a activarlo.</summary>
    internal static string Settings
    {
        get
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("EditionID") is string edition && edition.StartsWith("Core", StringComparison.Ordinal) ? "ms-settings:deviceencryption" : "";
        }
    }
}
