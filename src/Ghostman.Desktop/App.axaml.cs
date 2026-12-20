using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Ghostman.Desktop.Automation;
using Ghostman.Desktop.Themes;
using Ghostman.Desktop.Views;

namespace Ghostman.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeVariants.Register(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var uiDriver = UiDriverServer.TryStartFromEnvironment(() => desktop.Windows);
            desktop.Exit += (_, _) => uiDriver?.Dispose();

            if (Shell.Open(null, out var lockedPath) is { } shell)
            {
                ResponsePreview.EngineFolder = Path.Combine(shell.TempFolder, "PreviewEngine");
                var window = new MainWindow(shell.ViewModel);
                desktop.MainWindow = window;
                var restarting = false;
                var exited = 0;
                // Switching, adding an account and signing out restart on the profile accounts.json names (ADR 0034).
                // The normal close saves first; the restart happens only if the close went ahead (amendment point 2).
                Action restart = () =>
                {
                    if (Volatile.Read(ref exited) != 0) return;
                    foreach (var owned in window.OwnedWindows.ToList()) owned.Close();
                    restarting = true;
                    window.Close();
                    if (Volatile.Read(ref exited) == 0)
                        restarting = !window.IsVisible;
                };
                shell.ViewModel.RestartRequested = restart;
                if (shell.ViewModel.Account is { } account)
                    account.Restart = restart;
                desktop.Exit += (_, _) =>
                {
                    if (Interlocked.Exchange(ref exited, 1) != 0) return;
                    var shouldRestart = restarting;
                    restarting = false;
                    shell.Dispose(); // the lock goes before the new process starts, so it never meets its predecessor's
                    if (shouldRestart)
                    {
                        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                        start.Environment["GHOSTMAN_RESTART"] = "1";
                        Process.Start(start);
                    }
                };
            }
            else
            {
                // Closing the only window ends the app.
                desktop.MainWindow = new MessageDialog(
                    $"Ghostman is already open with this data, or its folder cannot be written:\n\n{lockedPath}\n\n" +
                    "Switch to the Ghostman window that is already open.", yesNo: false);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
