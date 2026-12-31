using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>The look the user picked; System follows the Windows app mode (Light or Dark). Every other value names a
/// palette in App/Themes. Stored by name so the order can change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemeChoice
{
    System, Light, Dark, Midnight, Mocha, Sakura, Paper,
    Fjord, Evergreen, Neon, Merlot, Obsidian, Abyss,
    Glacier, Matcha, Lavender, Apricot,
}
