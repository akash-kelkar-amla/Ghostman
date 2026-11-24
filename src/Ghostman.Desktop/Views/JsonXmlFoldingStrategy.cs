using System;
using System.Collections.Generic;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Folding strategy for JSON and XML content in AvaloniaEdit.
/// Detects multi-line JSON objects ({...}) / arrays ([...]) and XML elements.
/// </summary>
public class JsonXmlFoldingStrategy
{
    readonly XmlFoldingStrategy xmlStrategy = new();

    public void UpdateFoldings(FoldingManager manager, TextDocument document)
    {
        if (manager == null || document == null || document.TextLength == 0 || document.TextLength > 200_000) return;

        var text = document.Text;
        var firstNonWhitespace = text.AsSpan().TrimStart();
        if (firstNonWhitespace.StartsWith("<"))
        {
            try
            {
                xmlStrategy.UpdateFoldings(manager, document);
                return;
            }
            catch
            {
                // Fall through to brace folding if XML parsing fails
            }
        }

        var foldings = CreateBraceFoldings(document);
        manager.UpdateFoldings(foldings, firstErrorOffset: -1);
    }

    public IEnumerable<NewFolding> CreateBraceFoldings(TextDocument document)
    {
        var list = new List<NewFolding>();
        if (document == null || document.TextLength == 0) return list;

        var text = document.Text;
        var stack = new Stack<(char charType, int offset)>();
        bool inString = false;
        bool escape = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (escape)
            {
                escape = false;
                continue;
            }

            if (c == '\\' && inString)
            {
                escape = true;
                continue;
            }

            if (c == '"')
            {
                inString = !inString;
                continue;
            }

            if (inString) continue;

            if (c is '{' or '[')
            {
                stack.Push((c, i));
            }
            else if (c is '}' or ']')
            {
                char expected = c == '}' ? '{' : '[';
                if (stack.Count > 0 && stack.Peek().charType == expected)
                {
                    var (_, start) = stack.Pop();
                    var startLine = document.GetLineByOffset(start);
                    var endLine = document.GetLineByOffset(i);
                    if (startLine.LineNumber != endLine.LineNumber)
                    {
                        var name = c == '}' ? "{...}" : "[...]";
                        list.Add(new NewFolding(start, i + 1) { Name = name });
                    }
                }
            }
        }

        list.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return list;
    }
}
