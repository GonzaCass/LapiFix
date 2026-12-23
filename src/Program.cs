using System.Text;
using Microsoft.Web.WebView2.Core;

namespace LapiFix;

internal static class Program
{
    [STAThread]
    private static void Main(string[] arguments)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ApplicationConfiguration.Initialize();
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("LapiFix necesita Microsoft Edge WebView2, que viene con Windows 11 y con Edge. Instalalo desde la página de Microsoft y volvé a abrir LapiFix.",
                "Falta WebView2", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Links.Open("webview2");
            return;
        }
        Application.Run(new MainForm(arguments));
    }
}
