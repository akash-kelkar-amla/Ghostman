using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Ghostman.Core.Models;

namespace Ghostman.Desktop.Themes;

/// <summary>
/// Each palette is a theme variant that inherits Light or Dark (ADR 0059): Fluent controls take that base look, and
/// Ghostman's brushes come from the palette's own theme dictionary (Themes/&lt;Palette&gt;.axaml).
/// System is <see cref="ThemeVariant.Default"/>, which follows the operating system.
/// </summary>
public static class ThemeVariants
{
    static readonly ThemeVariant Midnight = new(nameof(ThemeChoice.Midnight), ThemeVariant.Dark);
    static readonly ThemeVariant Mocha = new(nameof(ThemeChoice.Mocha), ThemeVariant.Dark);
    static readonly ThemeVariant Sakura = new(nameof(ThemeChoice.Sakura), ThemeVariant.Light);
    static readonly ThemeVariant Paper = new(nameof(ThemeChoice.Paper), ThemeVariant.Light);

    /// <summary>The palettes with a dictionary of their own (System has none: it shows Light or Dark).</summary>
    public static readonly IReadOnlyDictionary<ThemeChoice, ThemeVariant> Palettes = new Dictionary<ThemeChoice, ThemeVariant>
    {
        [ThemeChoice.Light] = ThemeVariant.Light,
        [ThemeChoice.Dark] = ThemeVariant.Dark,
        [ThemeChoice.Midnight] = Midnight,
        [ThemeChoice.Mocha] = Mocha,
        [ThemeChoice.Sakura] = Sakura,
        [ThemeChoice.Paper] = Paper,
    };

    public static ThemeVariant For(ThemeChoice choice) =>
        Palettes.TryGetValue(choice, out var variant) ? variant : ThemeVariant.Default;

    /// <summary>Loads every palette into the application's theme dictionaries. Call once, before any window shows.</summary>
    public static void Register(Application app)
    {
        foreach (var (choice, variant) in Palettes)
            app.Resources.ThemeDictionaries[variant] =
                (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri($"avares://Ghostman.Desktop/Themes/{choice}.axaml"));
    }

    public static void Use(ThemeChoice choice)
    {
        if (Application.Current is { } app) app.RequestedThemeVariant = For(choice);
    }
}
