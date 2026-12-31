using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Ghostman.Core.Http;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// AvaloniaEdit line colorizer adapter that translates Core/Presentation syntax tokens and search match spans
/// into Avalonia theme brushes from the active application resources (Light/Dark themes).
/// This serves as the single adapter boundary between UI-free highlighters and the editor control.
/// </summary>
public class SpanColorizer : DocumentColorizingTransformer
{
    readonly Control? element;
    ColouredText? colouredText;
    TextSpan? highlightSpan;

    public static readonly IReadOnlyDictionary<JsonTokenKind, string> BrushKeys = new Dictionary<JsonTokenKind, string>
    {
        [JsonTokenKind.Key] = "JsonKeyBrush",
        [JsonTokenKind.String] = "JsonStringBrush",
        [JsonTokenKind.Number] = "JsonNumberBrush",
        [JsonTokenKind.Literal] = "JsonLiteralBrush",
        [JsonTokenKind.Punctuation] = "JsonPunctuationBrush",
        [JsonTokenKind.Variable] = "VariableBrush",
        [JsonTokenKind.MissingVariable] = "MissingVariableBrush",
    };

    public SpanColorizer(Control? element = null)
    {
        this.element = element;
    }

    public ColouredText? ColouredText
    {
        get => colouredText;
        set => colouredText = value;
    }

    public TextSpan? HighlightSpan
    {
        get => highlightSpan;
        set => highlightSpan = value;
    }

    public IBrush? ResolveBrush(string key) => ResolveBrush(element, key);

    /// <summary>The theme's brush for <paramref name="key"/> as <paramref name="element"/> sees it, else the application's.</summary>
    public static IBrush? ResolveBrush(Control? element, string key)
    {
        var theme = element?.ActualThemeVariant ?? Application.Current?.ActualThemeVariant ?? ThemeVariant.Default;
        if (element != null && element.TryFindResource(key, theme, out var res) && res is IBrush brush)
            return brush;
        if (Application.Current != null && Application.Current.TryFindResource(key, theme, out var appRes) && appRes is IBrush appBrush)
            return appBrush;
        return null;
    }

    public IBrush? GetBrushForKind(JsonTokenKind kind) =>
        BrushKeys.TryGetValue(kind, out var key) ? ResolveBrush(key) : null;

    public IBrush? GetMatchBrush() => ResolveBrush("MatchBrush");

    protected override void ColorizeLine(DocumentLine line)
    {
        var lineStart = line.Offset;
        var lineEnd = line.EndOffset;

        if (colouredText?.Tokens is { Count: > 0 } tokens)
        {
            var firstIdx = FindFirstRelevantToken(tokens, lineStart);
            for (var i = firstIdx; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (token.Start >= lineEnd) break;

                var tokenStart = token.Start;
                var tokenEnd = token.Start + token.Length;
                if (tokenEnd <= lineStart) continue;

                var from = Math.Max(lineStart, tokenStart);
                var to = Math.Min(lineEnd, tokenEnd);
                if (to <= from) continue;

                var brush = GetBrushForKind(token.Kind);
                if (brush != null)
                {
                    ChangeLinePart(from, to, el => el.TextRunProperties.SetForegroundBrush(brush));
                }
            }
        }

        if (highlightSpan is { Length: > 0 } span)
        {
            var hStart = span.Start;
            var hEnd = span.Start + span.Length;

            if (hEnd > lineStart && hStart < lineEnd)
            {
                var from = Math.Max(lineStart, hStart);
                var to = Math.Min(lineEnd, hEnd);
                if (to > from)
                {
                    var matchBrush = GetMatchBrush();
                    if (matchBrush != null)
                    {
                        ChangeLinePart(from, to, el => el.BackgroundBrush = matchBrush);
                    }
                }
            }
        }
    }

    static int FindFirstRelevantToken(IReadOnlyList<JsonToken> tokens, int lineStart)
    {
        int low = 0;
        int high = tokens.Count - 1;
        int result = tokens.Count;

        while (low <= high)
        {
            int mid = (low + high) / 2;
            if (tokens[mid].Start + tokens[mid].Length > lineStart)
            {
                result = mid;
                high = mid - 1;
            }
            else
            {
                low = mid + 1;
            }
        }

        return result;
    }
}
