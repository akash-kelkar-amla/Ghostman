namespace Ghostman.ViewModels;

/// <summary>How the response body is shown.</summary>
public enum ResponseView
{
    /// <summary>Indented when the body is JSON.</summary>
    Pretty,
    /// <summary>Exactly as received.</summary>
    Raw,
    /// <summary>Collapsible tree for JSON.</summary>
    Tree,
    /// <summary>The HTML body rendered as a page, offered only for HTML (ADR 0075).</summary>
    Preview,
}
