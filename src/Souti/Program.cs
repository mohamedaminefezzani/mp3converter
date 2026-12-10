using System.Globalization;
using System.Threading;
using System.Windows;
using Velopack;

namespace AudioDrop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack must handle installation events before any WPF initialization.
        VelopackApp.Build().SetArgs(args).SetAutoApplyOnStartup(true).Run();
        using var instance = new Mutex(true, @"Local\Souti.Desktop", out var first);
        if (!first) { MessageBox.Show("Souti est déjà ouvert.", "Souti"); return; }
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
