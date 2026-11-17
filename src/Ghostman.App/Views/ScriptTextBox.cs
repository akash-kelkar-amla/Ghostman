using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ghostman.Core.Scripting;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;

namespace Ghostman.Views;

/// <summary>
/// A code editor for pre-request and post-response scripts with completion (ADR 0035, point 11).
/// While typing and on Ctrl+Space, displays suggestions from ScriptCompletion via AvalonEdit's CompletionWindow.
/// </summary>
public class ScriptTextBox : CodeEditor
{
    CompletionWindow? completionWindow;
    IReadOnlyList<ScriptSuggestion> currentSuggestions = [];
    int completionStart;

    public ScriptTextBox()
    {
        TextArea.TextEntered += (_, _) => Suggest(invoked: false);
        TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (completionWindow != null && !completionWindow.IsVisible)
            {
                completionWindow = null;
                currentSuggestions = [];
            }
        };
        LostKeyboardFocus += (_, _) =>
        {
            completionWindow?.Close();
            completionWindow = null;
            currentSuggestions = [];
        };
    }

    /// <summary>True while the completion popup is shown (for tests and UI automation).</summary>
    public bool IsSuggesting => completionWindow != null && completionWindow.IsVisible;

    /// <summary>The items the popup offers now.</summary>
    public IReadOnlyList<ScriptSuggestion> Suggestions => currentSuggestions;

    /// <summary>Opens, refreshes or closes the completion window for the caret.</summary>
    public void Suggest(bool invoked = false)
    {
        var source = VariableTextBox.GetSource(this);
        var caret = CaretOffset;
        var result = (IsKeyboardFocused || IsKeyboardFocusWithin || invoked)
            ? ScriptCompletion.Suggest(Text, caret, scope => source?.ScriptNames(scope) ?? [], invoked)
            : null;

        if (result == null || result.Items.Count == 0)
        {
            currentSuggestions = [];
            completionWindow?.Close();
            completionWindow = null;
            return;
        }

        completionStart = result.Start;
        currentSuggestions = result.Items;

        if (completionWindow == null)
        {
            completionWindow = new CompletionWindow(TextArea);
            completionWindow.Closed += (_, _) =>
            {
                completionWindow = null;
                currentSuggestions = [];
            };
        }

        completionWindow.StartOffset = completionStart;
        completionWindow.EndOffset = caret;

        var data = completionWindow.CompletionList.CompletionData;
        data.Clear();
        foreach (var item in result.Items)
        {
            data.Add(new ScriptCompletionData(item, completionStart));
        }

        completionWindow.CompletionList.ListBox.SelectedIndex = 0;
        completionWindow.Show();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Suggest(invoked: true);
            e.Handled = true;
            return;
        }

        if (IsSuggesting && completionWindow != null)
        {
            var list = completionWindow.CompletionList.ListBox;
            switch (e.Key)
            {
                case Key.Down:
                    list.SelectedIndex = Math.Clamp(list.SelectedIndex + 1, 0, list.Items.Count - 1);
                    list.ScrollIntoView(list.SelectedItem);
                    e.Handled = true;
                    return;
                case Key.Up:
                    list.SelectedIndex = Math.Clamp(list.SelectedIndex - 1, 0, list.Items.Count - 1);
                    list.ScrollIntoView(list.SelectedItem);
                    e.Handled = true;
                    return;
                case Key.Enter or Key.Tab:
                    if (completionWindow.CompletionList.SelectedItem is ICompletionData data)
                    {
                        var win = completionWindow;
                        completionWindow = null;
                        currentSuggestions = [];
                        win.Close();
                        data.Complete(TextArea, new CompletionSegment(completionStart, CaretOffset - completionStart), e);
                        e.Handled = true;
                        return;
                    }
                    break;
                case Key.Escape:
                    completionWindow.Close();
                    completionWindow = null;
                    currentSuggestions = [];
                    e.Handled = true;
                    return;
            }
        }

        base.OnPreviewKeyDown(e);
    }

    sealed class ScriptCompletionData(ScriptSuggestion suggestion, int startOffset) : ICompletionData
    {
        public ImageSource? Image => null;
        public string Text => suggestion.Text;
        public object Content => CreateContent(suggestion);
        public object Description => suggestion.Detail;
        public double Priority => 0;

        static FrameworkElement CreateContent(ScriptSuggestion item)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var name = new TextBlock
            {
                Text = item.Text,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Cascadia Mono, Consolas")
            };
            var detail = new TextBlock
            {
                Text = item.Detail,
                Margin = new Thickness(10, 0, 0, 0)
            };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");

            panel.Children.Add(name);
            panel.Children.Add(detail);
            return panel;
        }

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            var currentCaret = textArea.Caret.Offset;
            var replaceLength = Math.Max(0, currentCaret - startOffset);
            textArea.Document.Replace(startOffset, replaceLength, suggestion.Text);
            textArea.Caret.Offset = startOffset + suggestion.Text.Length;
        }
    }

    sealed record CompletionSegment(int Offset, int Length) : ISegment
    {
        public int EndOffset => Offset + Length;
    }
}
