using System.IO;
using System.Windows;

namespace SpinCounter;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var english = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = english;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = english;
        if (args is ["--test", var file])
        {
            using var log = new StreamWriter(file);
            try { Checks.Run(log).GetAwaiter().GetResult(); return 0; }
            catch (Exception ex) { log.WriteLine(ex); return 1; }
        }
        var app = new Application();
        if (args is ["--snapshot", var dest])
        {
            try
            {
                var window = new MainWindow(true);
                window.Screenshot(dest + ".png", false);
                window.Screenshot(dest + "-demo.png", true);
                window.Close();
                return 0;
            }
            catch (Exception ex) { File.WriteAllText(dest + ".log", ex.ToString()); return 1; }
        }
        return app.Run(new MainWindow());
    }
}
