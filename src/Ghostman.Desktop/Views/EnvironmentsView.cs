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
/// Manages environments (charter area 8): the list on the left (right-click: Set as default, Rename, Export, Delete),
/// New Environment above it, Import and Globals below it, and the picked environment's variables on the right.
/// </summary>
public sealed class EnvironmentsView : UserControl
{
    readonly ListBox list;

    public static readonly IMultiValueConverter IsDefaultEnvironmentConverter =
        new FuncMultiValueConverter<object?, bool>(vals =>
        {
            var arr = vals.ToArray();
            return arr.Length == 2 && arr[0] is EnvironmentSet item && ReferenceEquals(item, arr[1]);
        });

    /// <summary>A list row: the environment's name, with a "Default" badge when it is the default (shared with <see cref="EnvironmentDialog"/>).</summary>
    internal static readonly IDataTemplate RowTemplate = new FuncDataTemplate<EnvironmentSet>((_, _) =>
    {
        var badge = new TextBlock
        {
            Text = "Default",
            FontSize = 11,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        badge[!TextBlock.ForegroundProperty] = badge.GetResourceObservable("AccentBrush").ToBinding();
        badge[!IsVisibleProperty] = new MultiBinding
        {
            Bindings =
            {
                new Binding(),
                new Binding("DataContext.DefaultEnvironment")
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(ListBox) },
                },
            },
            Converter = IsDefaultEnvironmentConverter,
        };
        DockPanel.SetDock(badge, Dock.Right);
        var name = new TextBlock
        {
            [!TextBlock.TextProperty] = new Binding(nameof(EnvironmentSet.Name)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return new DockPanel { Children = { badge, name } };
    });

    /// <summary>The picked environment's name with the Set as default / Clear default button, above its variables.</summary>
    internal static DockPanel EditorHeader()
    {
        var envTitle = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        envTitle[!TextBlock.TextProperty] = new Binding("Editing.Name");
        var defaultButton = new Button { Name = "SetDefaultEnvButton", Margin = new Thickness(8, 0, 0, 0) };
        defaultButton[!Button.CommandProperty] = new Binding(nameof(EnvironmentsViewModel.SetDefaultCommand));
        defaultButton[!Button.CommandParameterProperty] = new Binding(nameof(EnvironmentsViewModel.Editing));
        defaultButton[!ContentControl.ContentProperty] = new Binding(nameof(EnvironmentsViewModel.IsEditingDefault))
        {
            Converter = new FuncValueConverter<bool, string>(isDefault => isDefault ? "Clear default" : "Set as default"),
        };
        ToolTip.SetTip(defaultButton, "Pre-select this environment when Ghostman starts");
        DockPanel.SetDock(defaultButton, Dock.Right);
        var editorHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { defaultButton, envTitle } };
        DockPanel.SetDock(editorHeader, Dock.Top);
        return editorHeader;
    }

    public EnvironmentsView() : this(null) { }

    public EnvironmentsView(EnvironmentsViewModel? vm)
    {
        list = new ListBox
        {
            Name = "EnvironmentList",
            ItemTemplate = RowTemplate,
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

        var create = new Button
        {
            Name = "NewEnvButton",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { Icon.Named("PlusIcon"), new TextBlock { Text = "New Environment", VerticalAlignment = VerticalAlignment.Center } },
            },
        };
        create[!Button.CommandProperty] = new Binding(nameof(EnvironmentsViewModel.NewEnvironmentCommand));
        AutomationProperties.SetName(create, "New Environment");
        ToolTip.SetTip(create, "Create an environment and edit its variables");

        var emptyHint = Muted("No environments yet. Create one above, or Import.");
        emptyHint.Name = "EnvironmentListEmptyHint";
        emptyHint.Margin = new Thickness(2, 0, 0, 6);
        emptyHint[!IsVisibleProperty] = new Binding("Items.Count") { Converter = new FuncValueConverter<int, bool>(n => n == 0) };

        var import = new Button { Name = "ImportEnvButton", Content = "Import", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        import[!Button.CommandProperty] = new Binding(nameof(EnvironmentsViewModel.ImportCommand));
        ToolTip.SetTip(import, "Import a Postman environment");
        var globals = new Button { Name = "GlobalsButton", Content = "Globals", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        globals[!Button.CommandProperty] = new Binding(nameof(EnvironmentsViewModel.GlobalsCommand));
        ToolTip.SetTip(globals, "Variables every request can use");
        var notice = new TextBlock { Name = "EnvNoticeText", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        notice[!TextBlock.TextProperty] = new Binding(nameof(EnvironmentsViewModel.Notice));

        var left = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
        // Import and Globals share the row equally, so together they are as wide as New Environment.
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,*"), Margin = new Thickness(0, 6, 0, 0), Children = { import, globals } };
        Grid.SetColumn(globals, 2);
        DockPanel.SetDock(buttons, Dock.Bottom);
        DockPanel.SetDock(notice, Dock.Bottom);
        DockPanel.SetDock(create, Dock.Top);
        DockPanel.SetDock(emptyHint, Dock.Top);
        left.Children.AddRange([create, buttons, notice, emptyHint, list]);

        var grid = new VariablesGrid { Name = "EnvironmentVariables" };
        grid[!VariablesGrid.ItemsSourceProperty] = new Binding("Editing.Vars");

        var editorHeader = EditorHeader();

        var editor = new DockPanel { Children = { editorHeader, grid } };
        editor[!IsVisibleProperty] = new Binding(nameof(EnvironmentsViewModel.Editing)) { Converter = ObjectConverters.IsNotNull };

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
                Muted("Select an environment on the left to edit its variables, or create a new one."),
            },
        };
        emptyState[!IsVisibleProperty] = new Binding(nameof(EnvironmentsViewModel.Editing)) { Converter = ObjectConverters.IsNull };

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*"), Margin = new Thickness(4) };
        var right = new Panel { Children = { editor, emptyState } };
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

    /// <summary>Set default / Rename / Export / Delete for the environment of one list row (WPF: the item's context menu).</summary>
    internal static ContextMenu ItemMenu(EnvironmentsViewModel vm, Control row)
    {
        MenuItem Item(string icon, string header, System.Windows.Input.ICommand command) =>
            new() { Icon = Icon.Named(icon), Header = header, Command = command, [!MenuItem.CommandParameterProperty] = new Binding(nameof(DataContext)) { Source = row } };
        var setDefault = Item("StarIcon", "Set as default", vm.SetDefaultCommand);
        var menu = new ContextMenu
        {
            Items = { setDefault, new Separator(), Item("RenameIcon", "Rename", vm.RenameCommand), Item("ExportIcon", "Export", vm.ExportCommand), new Separator(), Item("DeleteIcon", "Delete", vm.DeleteCommand) },
        };
        menu.Opening += (_, _) => setDefault.Header = ReferenceEquals(row.DataContext, vm.DefaultEnvironment) ? "Clear default" : "Set as default";
        return menu;
    }
}
