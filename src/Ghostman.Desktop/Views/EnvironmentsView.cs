using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Manages environments (charter area 8): the list on the left (right-click: Rename, Export, Delete),
/// Import and Globals below it, and the picked environment's variables on the right.
/// </summary>
public sealed class EnvironmentsView : UserControl
{
    readonly ListBox list;

    public EnvironmentsView() : this(null) { }

    public EnvironmentsView(EnvironmentsViewModel? vm)
    {
        list = new ListBox
        {
            Name = "EnvironmentList",
            ItemTemplate = new FuncDataTemplate<EnvironmentSet>((env, _) =>
                new TextBlock { [!TextBlock.TextProperty] = new Binding(nameof(EnvironmentSet.Name)), TextTrimming = TextTrimming.CharacterEllipsis }),
        };
        list[!ItemsControl.ItemsSourceProperty] = new Binding(nameof(EnvironmentsViewModel.Items));
        list[!ListBox.SelectedItemProperty] = new Binding(nameof(EnvironmentsViewModel.Editing)) { Mode = BindingMode.TwoWay };
        AutomationProperties.SetName(list, "Environments");
        list.ContainerPrepared += (_, e) =>
        {
            if (DataContext is EnvironmentsViewModel evm)
            {
                e.Container.ContextMenu = ItemMenu(evm, e.Container);
                e.Container.ContextRequested += (_, _) => list.SelectedItem = e.Container.DataContext;
            }
        };

        var emptyHint = Muted("No environments yet. Use + New > Environment in the sidebar, or Import.");
        emptyHint.Name = "EnvironmentListEmptyHint";
        emptyHint.Margin = new Thickness(2, 0, 0, 6);
        emptyHint[!IsVisibleProperty] = new Binding("Items.Count") { Converter = new FuncValueConverter<int, bool>(n => n == 0) };

        var import = new Button { Name = "ImportEnvButton", Content = "Import...", Margin = new Thickness(0, 0, 4, 0) };
        import[!Button.CommandProperty] = new Binding(nameof(EnvironmentsViewModel.ImportCommand));
        ToolTip.SetTip(import, "Import a Postman environment");
        var globals = new Button { Name = "GlobalsButton", Content = "Globals..." };
        globals[!Button.CommandProperty] = new Binding(nameof(EnvironmentsViewModel.GlobalsCommand));
        ToolTip.SetTip(globals, "Variables every request can use");
        var notice = new TextBlock { Name = "EnvNoticeText", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        notice[!TextBlock.TextProperty] = new Binding(nameof(EnvironmentsViewModel.Notice));

        var left = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0), Children = { import, globals } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(notice, Dock.Bottom);
        DockPanel.SetDock(emptyHint, Dock.Top);
        left.Children.AddRange([buttons, notice, emptyHint, list]);

        var grid = new VariablesGrid { Name = "EnvironmentVariables" };
        grid[!VariablesGrid.ItemsSourceProperty] = new Binding("Editing.Vars");
        grid[!IsVisibleProperty] = new Binding(nameof(EnvironmentsViewModel.Editing)) { Converter = ObjectConverters.IsNotNull };

        var emptyState = new StackPanel
        {
            Name = "EnvironmentEmptyState",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "No environment selected", FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                Muted("Select an environment on the left to edit its variables, or create one from the sidebar."),
            },
        };
        emptyState[!IsVisibleProperty] = new Binding(nameof(EnvironmentsViewModel.Editing)) { Converter = ObjectConverters.IsNull };

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*"), Margin = new Thickness(4) };
        var right = new Panel { Children = { grid, emptyState } };
        Grid.SetColumn(right, 1);
        layout.Children.AddRange([left, right]);
        Content = layout;

        if (vm != null) DataContext = vm;
    }

    public void ScrollSelectedIntoView()
    {
        if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
    }

    TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        block[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        return block;
    }

    /// <summary>Rename / Export / Delete for the environment of one list row (WPF: the item's context menu).</summary>
    static ContextMenu ItemMenu(EnvironmentsViewModel vm, Control row)
    {
        MenuItem Item(string header, System.Windows.Input.ICommand command) =>
            new() { Header = header, Command = command, [!MenuItem.CommandParameterProperty] = new Binding(nameof(DataContext)) { Source = row } };
        return new ContextMenu
        {
            Items = { Item("Rename...", vm.RenameCommand), Item("Export...", vm.ExportCommand), new Separator(), Item("Delete", vm.DeleteCommand) },
        };
    }
}
