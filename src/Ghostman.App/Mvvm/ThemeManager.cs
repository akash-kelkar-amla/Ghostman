using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Ghostman.Core.Models;
using Microsoft.Win32;

namespace Ghostman.Mvvm;

/// <summary>
/// Applies the picked palette (Themes/&lt;ThemeChoice&gt;.xaml) and the shared control styles to every attached window.
/// Windows carry their own copy of the dictionaries (merged at index 0 = palette, 1 = styles) rather than the
/// Application, so a window works the same with or without an Application object (tests build windows without one).
/// </summary>
public static class ThemeManager
{
    // WPF objects belong to the thread that made them, so the theme state is per UI thread (the app has one;
    // tests run windows on several).
    [ThreadStatic] static List<WeakReference<Window>>? windows;
    [ThreadStatic] static ThemeChoice picked; // System (the default) until Use is called on this thread
    [ThreadStatic] static (string Font, int Size, bool Wrap)? editor; // the RequestSettings defaults until UseEditor is called

    static List<WeakReference<Window>> Windows => windows ??= new();

    static ThemeChoice Palette => picked == ThemeChoice.System ? ThemeChoice.Light : picked;

    public static bool IsDark => IsDarkPalette(Palette);

    /// <summary>The palette to show: the one picked, or for System, Light or Dark after the Windows app mode.</summary>
    public static ThemeChoice Resolve(ThemeChoice choice, bool systemIsDark) =>
        choice != ThemeChoice.System ? choice : systemIsDark ? ThemeChoice.Dark : ThemeChoice.Light;

    /// <summary>Dark palettes get the dark Windows title bar.</summary>
    public static bool IsDarkPalette(ThemeChoice palette) => palette is ThemeChoice.Dark or ThemeChoice.Midnight or ThemeChoice.Mocha;

    /// <summary>Switches every attached window to the theme for <paramref name="choice"/>.</summary>
    public static void Use(ThemeChoice choice)
    {
        picked = Resolve(choice, SystemIsDark());
        Windows.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var reference in Windows.ToList())
            if (reference.TryGetTarget(out var window)) Apply(window, replace: true);
    }

    /// <summary>Sets the code editors' font, size and word wrap in every attached window (the editor style reads them).</summary>
    public static void UseEditor(string font, int size, bool wrap)
    {
        editor = (font, size, wrap);
        Windows.RemoveAll(w => !w.TryGetTarget(out _));
        foreach (var reference in Windows.ToList())
            if (reference.TryGetTarget(out var window)) ApplyEditor(window);
    }

    static void ApplyEditor(Window window)
    {
        var defaults = new RequestSettings();
        var (font, size, wrap) = editor ?? (defaults.EditorFont, defaults.EditorFontSize, defaults.WordWrap);
        window.Resources["EditorFont"] = new FontFamily($"{font}, Consolas"); // Consolas when the font is not installed
        window.Resources["EditorFontSize"] = (double)size;
        window.Resources["EditorWordWrap"] = wrap;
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
        var colours = new ResourceDictionary { Source = Uri(Palette.ToString()) };
        var merged = window.Resources.MergedDictionaries;
        if (replace) merged[0] = colours;
        else
        {
            merged.Insert(0, colours);
            merged.Insert(1, new ResourceDictionary { Source = Uri("Styles") });
            window.SetResourceReference(Window.BackgroundProperty, "WindowBackground");
            window.SetResourceReference(Window.ForegroundProperty, "TextBrush");
            window.FontFamily = UiFont;
            window.FontSize = 13;
            ApplyEditor(window);
        }
        SetDarkTitleBar(window, IsDark);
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
