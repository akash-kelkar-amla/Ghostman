using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Ghostman.Core.Models;
using Microsoft.Win32;

namespace Ghostman.Mvvm;

/// <summary>
/// Applies the light or dark palette (Themes/*.xaml) and the shared control styles to every attached window.
/// Windows carry their own copy of the dictionaries (merged at index 0 = palette, 1 = styles) rather than the
/// Application, so a window works the same with or without an Application object (tests build windows without one).
/// </summary>
public static class ThemeManager
{
    // WPF objects belong to the thread that made them, so the theme state is per UI thread (the app has one;
    // tests run windows on several).
    [ThreadStatic] static List<WeakReference<Window>>? windows;
    [ThreadStatic] static bool isDark;

    static List<WeakReference<Window>> Windows => windows ??= new();

    public static bool IsDark => isDark;

    /// <summary>Dark when picked, or when the choice is System and Windows is in dark app mode.</summary>
    public static bool Resolve(ThemeChoice choice, bool systemIsDark) => choice == ThemeChoice.Dark || (choice == ThemeChoice.System && systemIsDark);

    /// <summary>Switches every attached window to the theme for <paramref name="choice"/>.</summary>
    public static void Use(ThemeChoice choice)
    {
        isDark = Resolve(choice, SystemIsDark());
        Windows.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var reference in Windows.ToList())
            if (reference.TryGetTarget(out var window)) Apply(window, replace: true);
    }

    /// <summary>Gives a window the current theme and keeps it in step when the theme changes. Call once, before showing it.</summary>
    public static void Attach(Window window)
    {
        var reference = new WeakReference<Window>(window);
        Windows.Add(reference);
        // A closed window cannot be re-themed (EnsureHandle throws), so stop tracking it when it closes.
        window.Closed += (_, _) => Windows.Remove(reference);
        Apply(window, replace: false);
    }

    static void Apply(Window window, bool replace)
    {
        var palette = new ResourceDictionary { Source = Uri(isDark ? "Dark" : "Light") };
        var merged = window.Resources.MergedDictionaries;
        if (replace) merged[0] = palette;
        else
        {
            merged.Insert(0, palette);
            merged.Insert(1, new ResourceDictionary { Source = Uri("Styles") });
            window.SetResourceReference(Window.BackgroundProperty, "WindowBackground");
            window.SetResourceReference(Window.ForegroundProperty, "TextBrush");
            window.FontFamily = UiFont;
            window.FontSize = 13;
        }
        SetDarkTitleBar(window, isDark);
    }

    // Segoe UI Variable ships with Windows 11; older Windows falls back to Segoe UI.
    static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");

    static Uri Uri(string name) => new($"/Ghostman;component/Themes/{name}.xaml", UriKind.Relative);

    static bool SystemIsDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    // The title bar is drawn by Windows, not WPF; ask it for its dark variant (Windows 10 1903+; ignored elsewhere).
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    static void SetDarkTitleBar(Window window, bool dark)
    {
        var value = dark ? 1 : 0;
        DwmSetWindowAttribute(new WindowInteropHelper(window).EnsureHandle(), 20, ref value, sizeof(int));
    }
}
