namespace Ghostman.ViewModels;

/// <summary>A run of characters in a text, e.g. the current search match.</summary>
public readonly record struct TextSpan(int Start, int Length);
