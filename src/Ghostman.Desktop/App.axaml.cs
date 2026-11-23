using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            if (Shell.Open(null, out var lockedPath) is { } shell)
            {
                desktop.MainWindow = new MainWindow(shell.ViewModel);
                desktop.Exit += (_, _) => shell.Dispose();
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
