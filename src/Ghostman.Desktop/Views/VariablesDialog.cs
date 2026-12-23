using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Ghostman.Core.Models;

namespace Ghostman.Desktop.Views;

/// <summary>Edits the globals or one collection's variables (ADR 0024), as the WPF VariablesDialog. Esc or Close closes it.</summary>
public sealed class VariablesDialog : DialogWindow
{
    public VariablesDialog(string title, ObservableCollection<Variable> variables)
    {
        Title = title;
        Width = 760;
        Height = 400;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        var close = new Button { Name = "CloseButton", Content = "Close", MinWidth = 64, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        close.Click += (_, _) => Close();
        var hint = new TextBlock
        {
            Text = "Lookup order: the active environment, then the collection's variables, then the globals. Requests and scripts use the current value; exports and sync carry only the initial one, and never a secret.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        hint[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();

        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(hint);

        var panel = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        panel.Children.Add(bottom);
        panel.Children.Add(new VariablesGrid { Name = "VariableList", ItemsSource = variables });
        Content = panel;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
