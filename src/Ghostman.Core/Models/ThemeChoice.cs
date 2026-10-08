using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>The look the user picked; System follows the Windows app mode. Stored by name so the order can change.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemeChoice { System, Light, Dark }
