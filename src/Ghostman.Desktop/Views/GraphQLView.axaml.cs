using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>The Query tab of a GraphQL request (ADR 0094). All logic lives in <see cref="GraphQLViewModel"/>.</summary>
public partial class GraphQLView : UserControl
{
    public GraphQLView()
    {
        InitializeComponent();
        // A tick the query could not take goes back; the binding does not read the value again while it is writing it.
        GraphQLExplorer.AddHandler(ToggleButton.IsCheckedChangedEvent, (_, e) =>
        {
            if (e.Source is CheckBox box)
                Dispatcher.UIThread.Post(() => { if (box.DataContext is GraphQLExplorerNode node) box.SetCurrentValue(ToggleButton.IsCheckedProperty, node.IsChecked); });
        });
        // A problem that has a place in the query takes the caret there.
        GraphQLProblemsList.SelectionChanged += (_, _) =>
        {
            if (GraphQLProblemsList.SelectedItem is not GraphQLProblemLine line) return;
            GraphQLProblemsList.SelectedItem = null;   // so the same line can be clicked again
            if (line.Start is not { } start) return;
            GraphQLQueryBox.CaretIndex = start;
            GraphQLQueryBox.TextArea.Caret.BringCaretToView();
            GraphQLQueryBox.TextArea.Focus();
        };
    }
}
