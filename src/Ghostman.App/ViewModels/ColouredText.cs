using Ghostman.Core.Http;

namespace Ghostman.ViewModels;

/// <summary>A text together with the coloured tokens in it, for a view that can paint them.</summary>
public record ColouredText(string Text, IReadOnlyList<JsonToken> Tokens);
