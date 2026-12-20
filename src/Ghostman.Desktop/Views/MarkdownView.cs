using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Lightweight, zero-dependency Markdown renderer for Ghostman documentation (ADR 0087).
/// Supports headings, paragraphs, bold, italic, inline code, fenced code blocks, lists, blockquotes, tables, and rules.
/// </summary>
public partial class MarkdownView : UserControl
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, monospace");

    [GeneratedRegex(@"(\*\*[^*]+\*\*|\*[^*]+\*|`[^`]+`)")]
    private static partial Regex InlineTokenRegex();

    readonly StackPanel stack;

    public MarkdownView()
    {
        stack = new StackPanel { Spacing = 8, Margin = new Thickness(4, 2) };
        Content = new ScrollViewer { Content = stack };
    }

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty)
            Render(change.GetNewValue<string?>() ?? "");
    }

    void Render(string markdown)
    {
        stack.Children.Clear();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            stack.Children.Add(MutedText("No documentation yet."));
            return;
        }

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                i++;
                continue;
            }

            // Fenced code block
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var sb = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++; // skip closing fence
                stack.Children.Add(CreateCodeBlock(sb.ToString()));
                continue;
            }

            // Horizontal rule
            if (trimmed is "---" or "***" or "___")
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 4),
                    Background = Brush("BorderBrushX", Brushes.Gray),
                });
                i++;
                continue;
            }

            // Heading
            var headingLevel = CountLeadingHashes(trimmed);
            if (headingLevel > 0 && trimmed.Length > headingLevel && trimmed[headingLevel] == ' ')
            {
                var text = trimmed[(headingLevel + 1)..].Trim();
                stack.Children.Add(CreateHeading(text, headingLevel));
                i++;
                continue;
            }

            // Blockquote
            if (trimmed.StartsWith("> ", StringComparison.Ordinal))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith("> ", StringComparison.Ordinal))
                {
                    quoteLines.Add(lines[i].Trim()[2..]);
                    i++;
                }
                stack.Children.Add(CreateBlockquote(string.Join(" ", quoteLines)));
                continue;
            }

            // Markdown table (header + separator)
            if (trimmed.StartsWith('|') && i + 1 < lines.Length && IsTableSeparator(lines[i + 1]))
            {
                var tableLines = new List<string> { trimmed };
                i += 2; // skip header and separator
                while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                {
                    tableLines.Add(lines[i].Trim());
                    i++;
                }
                stack.Children.Add(CreateTable(tableLines));
                continue;
            }

            // Bullet or numbered list
            if (IsListItem(trimmed, out var marker, out var itemText))
            {
                var listPanel = new StackPanel { Spacing = 4, Margin = new Thickness(8, 0, 0, 0) };
                while (i < lines.Length && IsListItem(lines[i].Trim(), out marker, out itemText))
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
                    var bullet = new TextBlock
                    {
                        Text = marker,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = Brush("MutedBrush", Brushes.Gray),
                        VerticalAlignment = VerticalAlignment.Top,
                    };
                    var content = CreateInlineText(itemText);
                    Grid.SetColumn(content, 1);
                    row.Children.Add(bullet);
                    row.Children.Add(content);
                    listPanel.Children.Add(row);
                    i++;
                }
                stack.Children.Add(listPanel);
                continue;
            }

            // Paragraph
            var para = new List<string>();
            while (i < lines.Length)
            {
                var t = lines[i].Trim();
                if (string.IsNullOrEmpty(t) || t.StartsWith("```") || CountLeadingHashes(t) > 0
                    || t.StartsWith("> ") || IsListItem(t, out _, out _) || t is "---" or "***" or "___"
                    || (t.StartsWith('|') && i + 1 < lines.Length && IsTableSeparator(lines[i + 1])))
                    break;
                para.Add(t);
                i++;
            }
            stack.Children.Add(CreateInlineText(string.Join(" ", para)));
        }
    }

    Control CreateHeading(string text, int level)
    {
        var size = level switch { 1 => 20, 2 => 16.5, 3 => 14, _ => 13 };
        var tb = CreateInlineText(text, size, FontWeight.SemiBold);
        tb.Margin = new Thickness(0, level == 1 ? 2 : 6, 0, 0);
        if (level > 2) return tb;

        return new Border
        {
            BorderBrush = Brush("BorderBrushX", Brushes.Gray),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 4),
            Child = tb,
        };
    }

    Border CreateCodeBlock(string code) => new()
    {
        Background = Brush("SurfaceBrush", Brushes.Transparent),
        BorderBrush = Brush("BorderBrushX", Brushes.Gray),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8),
        Child = new SelectableTextBlock
        {
            Text = code,
            FontFamily = MonoFont,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        },
    };

    Border CreateBlockquote(string text) => new()
    {
        BorderBrush = Brush("AccentBrush", Brushes.DodgerBlue),
        BorderThickness = new Thickness(3, 0, 0, 0),
        Padding = new Thickness(10, 2, 0, 2),
        Child = CreateInlineText(text, foreground: Brush("MutedBrush", Brushes.Gray)),
    };

    Border CreateTable(List<string> rows)
    {
        var parsed = rows.Select(ParseTableRow).ToList();
        var colCount = parsed.Max(r => r.Count);
        var grid = new Grid();
        for (var c = 0; c < colCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var r = 0; r < parsed.Count; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (var r = 0; r < parsed.Count; r++)
        {
            for (var c = 0; c < colCount; c++)
            {
                var cellText = c < parsed[r].Count ? parsed[r][c] : "";
                var cell = new Border
                {
                    BorderBrush = Brush("BorderBrushX", Brushes.Gray),
                    BorderThickness = new Thickness(0, 0, c < colCount - 1 ? 1 : 0, r < parsed.Count - 1 ? 1 : 0),
                    Padding = new Thickness(8, 5),
                    Background = r == 0 ? Brush("SurfaceBrush", Brushes.Transparent) : Brushes.Transparent,
                    Child = CreateInlineText(cellText, weight: r == 0 ? FontWeight.SemiBold : FontWeight.Normal),
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        return new Border
        {
            BorderBrush = Brush("BorderBrushX", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Child = grid,
        };
    }

    SelectableTextBlock CreateInlineText(string text, double fontSize = 13, FontWeight weight = FontWeight.Normal, IBrush? foreground = null)
    {
        var tb = new SelectableTextBlock
        {
            FontSize = fontSize,
            FontWeight = weight,
            TextWrapping = TextWrapping.Wrap,
        };
        if (foreground != null) tb.Foreground = foreground;

        var inlines = tb.Inlines ??= new InlineCollection();
        var lastIndex = 0;
        foreach (Match match in InlineTokenRegex().Matches(text))
        {
            if (match.Index > lastIndex)
                inlines.Add(new Run(text[lastIndex..match.Index]));

            var tok = match.Value;
            if (tok.StartsWith("**", StringComparison.Ordinal))
                inlines.Add(new Run(tok[2..^2]) { FontWeight = FontWeight.Bold });
            else if (tok.StartsWith('*'))
                inlines.Add(new Run(tok[1..^1]) { FontStyle = FontStyle.Italic });
            else if (tok.StartsWith('`'))
                inlines.Add(new Run(tok[1..^1])
                {
                    FontFamily = MonoFont,
                    Foreground = Brush("AccentBrush", Brushes.DodgerBlue),
                });

            lastIndex = match.Index + match.Length;
        }
        if (lastIndex < text.Length)
            inlines.Add(new Run(text[lastIndex..]));

        return tb;
    }

    TextBlock MutedText(string text) => new()
    {
        Text = text,
        FontStyle = FontStyle.Italic,
        Foreground = Brush("MutedBrush", Brushes.Gray),
    };

    IBrush Brush(string key, IBrush fallback) =>
        Application.Current != null && Application.Current.TryFindResource(key, ActualThemeVariant, out var res) && res is IBrush b
            ? b
            : fallback;

    static int CountLeadingHashes(string s)
    {
        var count = 0;
        while (count < s.Length && count < 6 && s[count] == '#') count++;
        return count;
    }

    static bool IsTableSeparator(string line)
    {
        var t = line.Trim();
        return t.StartsWith('|') && t.Contains("---");
    }

    static List<string> ParseTableRow(string line) =>
        line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToList();

    static bool IsListItem(string trimmed, out string marker, out string text)
    {
        if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            marker = "•";
            text = trimmed[2..].Trim();
            return true;
        }

        var dot = trimmed.IndexOf(". ", StringComparison.Ordinal);
        if (dot > 0 && dot <= 3 && trimmed[..dot].All(char.IsDigit))
        {
            marker = trimmed[..(dot + 1)];
            text = trimmed[(dot + 2)..].Trim();
            return true;
        }

        marker = "";
        text = "";
        return false;
    }
}
