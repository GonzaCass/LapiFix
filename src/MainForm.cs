using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LapiFix;

/// <summary>Ventana sin bordes que aloja la interfaz web embebida.</summary>
internal sealed class MainForm : Form
{
    private const string Origin = "https://lapifix.localhost/";
    private readonly WebView2 view = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(10, 10, 10) };
    private readonly Bridge bridge;

    internal MainForm(string[] arguments)
    {
        Text = "LapiFix";
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("icon.ico")!) Icon = new Icon(icon);
        BackColor = Color.FromArgb(10, 10, 10);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.Sizable;
        StartPosition = FormStartPosition.Manual;
        double scale = DeviceDpi / 96d;
        Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min((int)(860 * scale), area.Width), Math.Min((int)(560 * scale), area.Height));
        Size = new Size(Math.Min((int)(1200 * scale), area.Width), Math.Min((int)(800 * scale), area.Height));
        Location = new Point(area.X + (area.Width - Width) / 2, area.Y + (area.Height - Height) / 2);
        bridge = new Bridge(this, arguments, Send);
        Controls.Add(view);
        Load += async (_, _) => await StartView();
        Resize += (_, _) => Script($"window.__lapiWin&&window.__lapiWin({(WindowState == FormWindowState.Maximized ? "true" : "false")})");
        FormClosed += (_, _) => bridge.Dispose();
    }

    private async Task StartView()
    {
        try
        {
            // Windows no permite compartir el perfil entre una ventana normal y otra elevada.
            string profile = Path.Combine(WindowsTools.DataFolder, WindowsTools.IsAdministrator ? "WebView2-admin" : "WebView2");
            CoreWebView2EnvironmentOptions? options = null;
#if PRUEBA // Solo para manejar la interfaz desde pruebas automáticas: dotnet publish -p:DefineConstants=PRUEBA
            options = new CoreWebView2EnvironmentOptions("--remote-debugging-port=9333");
#endif
            await view.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, profile, options));
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "No se pudo abrir la interfaz", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = Serve(core.Environment, new Uri(e.Request.Uri).AbsolutePath);
        core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin, StringComparison.Ordinal);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        await core.AddScriptToExecuteOnDocumentCreatedAsync("window.ipc={postMessage:m=>chrome.webview.postMessage(m)};");
        core.Navigate(Origin);
        view.Focus();
    }

    private static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment environment, string path)
    {
        string name = path == "/" ? "index.html" : path.TrimStart('/');
        string type = Path.GetExtension(name) switch { ".js" => "text/javascript", ".css" => "text/css", _ => "text/html" };
        var body = typeof(MainForm).Assembly.GetManifestResourceStream("ui/" + name);
        return body is null
            ? environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : environment.CreateWebResourceResponse(body, 200, "OK", $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store");
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return;
        string message = e.TryGetWebMessageAsString();
        if (message.StartsWith("win:", StringComparison.Ordinal)) WindowCommand(message[4..]);
        else await bridge.Handle(message);
    }

    /// <summary>Llama a una función global de la interfaz desde cualquier hilo.</summary>
    private void Send(string function, object value) =>
        Script($"window.{function}&&window.{function}({JsonSerializer.Serialize(value, Bridge.Json)})");

    private void Script(string code)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (view.CoreWebView2 is { } core) _ = core.ExecuteScriptAsync(code); }); }
        catch (InvalidOperationException) { /* La ventana se cerró entre medio. */ }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && bridge.Busy is { } reason)
        {
            e.Cancel = true;
            Send("__lapiEvent", new { type = "blocked", page = reason.Page, text = reason.Text });
        }
        base.OnFormClosing(e);
    }

    private void WindowCommand(string command)
    {
        int hit = command switch
        {
            "drag" => 2, "w" => 10, "e" => 11, "n" => 12, "nw" => 13, "ne" => 14, "s" => 15, "sw" => 16, "se" => 17, _ => 0
        };
        if (hit != 0)
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, hit, 0);
        }
        else if (command == "min") WindowState = FormWindowState.Minimized;
        else if (command == "max") WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        else if (command == "close") Close();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    // La ventana conserva el marco de Windows (sombra, acople y animaciones) pero todo su tamaño es área cliente.
    protected override void WndProc(ref Message m)
    {
        const int calculateSize = 0x83;
        if (m.Msg == calculateSize && m.WParam != 0)
        {
            if (IsZoomed(Handle))
            {
                var rect = Marshal.PtrToStructure<Rect>(m.LParam);
                Rectangle area = Screen.FromRectangle(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom)).WorkingArea;
                Marshal.StructureToPtr(new Rect { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom }, m.LParam, false);
            }
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int size);
}
