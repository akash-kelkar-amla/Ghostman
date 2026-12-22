using Ghostman.Core.GraphQL;

namespace Ghostman.ViewModels;

/// <summary>One line of the Messages tab: something that arrived on, or happened to, an open stream (ADR 0094).</summary>
public sealed class StreamMessageViewModel(StreamEvent e)
{
    const int PreviewLength = 300;   // the list shows one line; the whole text is shown under it

    public string Text { get; } = e.Text;
    public string Time { get; } = e.At.ToString("HH:mm:ss.fff");
    public string Kind { get; } = e.Kind.ToString();
    public bool IsError { get; } = e.Kind == StreamEventKind.Error;
    public bool IsMessage { get; } = e.Kind is StreamEventKind.Message or StreamEventKind.Error;
    public string Preview { get; } = (e.Text.Length > PreviewLength ? e.Text[..PreviewLength] + "…" : e.Text).ReplaceLineEndings(" ");

    /// <summary>What screen readers read for the line.</summary>
    public override string ToString() => $"{Kind} at {Time}: {Preview}";
}
