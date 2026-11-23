using Avalonia;
using Avalonia.Headless;
using Ghostman.Desktop;

[assembly: AvaloniaTestApplication(typeof(Ghostman.Desktop.Tests.TestApp))]

namespace Ghostman.Desktop.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
