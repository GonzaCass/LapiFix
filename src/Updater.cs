using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace LapiFix;

internal sealed record UpdateInfo(string Current, string Latest, bool Available, string? Url, long Size, string Notes);

internal static class Updater
{
    internal const string Repository = "GonzaCass/LapiFix";
    private const string DownloadPrefix = "https://github.com/" + Repository + "/releases/download/";
    private static readonly HttpClient http = CreateClient();
    internal static string Version { get; } = typeof(Updater).Assembly.GetName().Version!.ToString(3);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LapiFix", Version));
        return client;
    }

    internal static async Task<UpdateInfo> Check()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            string json = await http.GetStringAsync($"https://api.github.com/repos/{Repository}/releases/latest", timeout.Token).ConfigureAwait(false);
            return Parse(json, Version);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException)
        {
            throw new InvalidOperationException("No se pudo consultar GitHub. Revisá la conexión y probá de nuevo.");
        }
    }

    internal static UpdateInfo Parse(string json, string current)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? current;
        string? url = null;
        long size = 0;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            string link = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (!IsInstaller(link)) continue;
            url = link;
            size = asset.GetProperty("size").GetInt64();
            break;
        }
        bool newer = System.Version.TryParse(tag.TrimStart('v', 'V'), out var latest) && latest > System.Version.Parse(current);
        return new UpdateInfo("v" + current, tag, newer, url, size, root.GetProperty("body").GetString() ?? "");
    }

    private static bool IsInstaller(string link) =>
        link.StartsWith(DownloadPrefix, StringComparison.Ordinal) && Path.GetFileName(link).StartsWith("LapiFix-Setup-", StringComparison.Ordinal) &&
        link.EndsWith(".exe", StringComparison.Ordinal);

    /// <summary>Baja el instalador y lo abre. El instalador cierra LapiFix, lo reemplaza y lo vuelve a abrir.</summary>
    internal static async Task Install(string url, long size, Action<int> progress)
    {
        if (!IsInstaller(url)) throw new InvalidOperationException("La dirección de la actualización no es de LapiFix.");
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "LapiFix-update")).FullName;
        string target = Path.Combine(folder, Path.GetFileName(url));
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await using var file = File.Create(target);
            var buffer = new byte[128 * 1024];
            long done = 0;
            int count, shown = -1;
            while ((count = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
                done += count;
                int percent = size > 0 ? (int)Math.Min(100, 100 * done / size) : 0;
                if (percent != shown) progress(shown = percent);
            }
            if (done != size) throw new IOException("La descarga llegó incompleta.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            File.Delete(target);
            throw new InvalidOperationException("No se pudo descargar la actualización. Probá de nuevo o bajala desde GitHub.");
        }
        using var process = Process.Start(new ProcessStartInfo(target, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS") { UseShellExecute = true });
    }
}
