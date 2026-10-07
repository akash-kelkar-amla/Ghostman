using System.Windows;

namespace Ghostman;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // exit code 0 = pass; a failed check throws
        if (e.Args.Contains("--selftest")) { Sender.SelfTest(); Shutdown(); return; }
        base.OnStartup(e);
    }
}
