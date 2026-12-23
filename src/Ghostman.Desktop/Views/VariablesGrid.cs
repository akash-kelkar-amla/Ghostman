using System;
using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Ghostman.Core.Models;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Edits an ObservableCollection of Variable items (variables for a collection, environment, or globals) without external DataGrid.
/// </summary>
public class VariablesGrid : UserControl
{
    public static readonly StyledProperty<ObservableCollection<Variable>?> ItemsSourceProperty =
        AvaloniaProperty.Register<VariablesGrid, ObservableCollection<Variable>?>(nameof(ItemsSource));

    public ObservableCollection<Variable>? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    const double MinTableWidth = 560;

    readonly StackPanel rowsPanel = new();
    readonly Border emptyHint = new()
    {
        Name = "VariablesEmptyHint",
        Margin = new Thickness(0, 0, 0, 8),
        Padding = new Thickness(12, 8),
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
    };
    readonly Button addButton = new()
    {
        Name = "AddVariableButton",
        Content = "+ Add variable",
        Classes = { "quiet" },
        Margin = new Thickness(0, 6, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    static VariablesGrid()
    {
        ItemsSourceProperty.Changed.AddClassHandler<VariablesGrid>((g, e) =>
            g.OnItemsSourceChanged(e.OldValue as ObservableCollection<Variable>, e.NewValue as ObservableCollection<Variable>));
    }

    public VariablesGrid()
    {
        emptyHint[!Border.BackgroundProperty] = this.GetResourceObservable("InputBackground").ToBinding();
        emptyHint[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderBrushX").ToBinding();

        var emptyStack = new StackPanel { Spacing = 2 };
        var line1 = new TextBlock
        {
            Text = "No variables defined. Enter a variable key and value below to get started.",
            FontStyle = FontStyle.Italic,
        };
        line1[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        var line2 = new TextBlock
        {
            Text = "Reference variables in URLs, headers, and bodies using {{variable_name}}.",
            FontSize = 11,
        };
        line2[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        emptyStack.Children.AddRange(new[] { line1, line2 });
        emptyHint.Child = emptyStack;

        addButton[!Button.ForegroundProperty] = this.GetResourceObservable("AccentBrush").ToBinding();
        addButton.Click += (_, _) =>
        {
            if (ItemsSource == null) return;
            ItemsSource.Add(new Variable { Key = "", Value = "", Enabled = true });
        };

        var header = BuildHeader();

        var mainStack = new StackPanel
        {
            Children = { emptyHint, Ruled(header, 30), rowsPanel, addButton },
        };

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = mainStack,
        };
        // Fills the width; in a narrow window the table scrolls sideways instead of cutting columns off.
        scroll.SizeChanged += (_, e) => mainStack.Width = Math.Max(MinTableWidth, e.NewSize.Width);
        Content = scroll;
    }

    /// <summary>A table line, as in KeyValueGrid: a hairline under the row, cells borderless until hovered or focused (Styles.axaml).</summary>
    Border Ruled(Control row, double height)
    {
        var line = new Border { Child = row, MinHeight = height, BorderThickness = new Thickness(0, 0, 0, 1) };
        line[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderBrushX").ToBinding();
        return line;
    }

    Grid BuildHeader()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("32,1.2*,*,*,60,*,32"),
        };

        var allCheck = new CheckBox
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = true,
        };
        AutomationProperties.SetName(allCheck, "Toggle all variables");
        allCheck.IsCheckedChanged += (_, _) =>
        {
            if (ItemsSource == null) return;
            var on = allCheck.IsChecked ?? false;
            foreach (var v in ItemsSource) v.Enabled = on;
        };
        Grid.SetColumn(allCheck, 0);

        TextBlock HeaderText(string text)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontWeight = FontWeight.SemiBold,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0),
            };
            tb[!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
            return tb;
        }

        var colKey = HeaderText("Variable"); Grid.SetColumn(colKey, 1);
        var colInitial = HeaderText("Initial value"); Grid.SetColumn(colInitial, 2);
        ToolTip.SetTip(colInitial, "Shared: the value exports and sync carry");
        var colVal = HeaderText("Current value"); Grid.SetColumn(colVal, 3);
        ToolTip.SetTip(colVal, "Used by requests and written by scripts; stays on this device");
        var colSec = HeaderText("Secret"); Grid.SetColumn(colSec, 4);
        var colDesc = HeaderText("Description"); Grid.SetColumn(colDesc, 5);

        grid.Children.AddRange(new Control[] { allCheck, colKey, colInitial, colVal, colSec, colDesc });
        return grid;
    }

    void OnItemsSourceChanged(ObservableCollection<Variable>? oldList, ObservableCollection<Variable>? newList)
    {
        if (oldList != null) oldList.CollectionChanged -= OnCollectionChanged;
        if (newList != null) newList.CollectionChanged += OnCollectionChanged;
        RebuildRows();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildRows();

    void RebuildRows()
    {
        rowsPanel.Children.Clear();
        var count = ItemsSource?.Count ?? 0;
        emptyHint.IsVisible = count == 0;

        if (ItemsSource == null) return;

        foreach (var v in ItemsSource)
        {
            rowsPanel.Children.Add(Ruled(BuildRow(v), 34));
        }
    }

    Control BuildRow(Variable v)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("32,1.2*,*,*,60,*,32"),
        };

        var check = new CheckBox
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = v.Enabled,
        };
        AutomationProperties.SetName(check, "Enabled");
        check.IsCheckedChanged += (_, _) => v.Enabled = check.IsChecked ?? false;
        Grid.SetColumn(check, 0);

        var keyBox = new TextBox
        {
            Text = v.Key,
            Watermark = "Variable",
            Margin = new Thickness(2, 0),
        };
        AutomationProperties.SetName(keyBox, "Variable key");
        keyBox.TextChanged += (_, _) => v.Key = keyBox.Text ?? "";
        Grid.SetColumn(keyBox, 1);

        var valBox = new TextBox
        {
            Text = v.Value,
            Watermark = "Current value",
            Margin = new Thickness(2, 0),
            PasswordChar = v.Secret ? '•' : '\0',
        };
        AutomationProperties.SetName(valBox, "Variable current value");
        valBox.TextChanged += (_, _) => v.Value = valBox.Text ?? "";
        Grid.SetColumn(valBox, 3);

        var initialBox = new TextBox
        {
            Text = v.Initial,
            Watermark = "Initial value",
            Margin = new Thickness(2, 0),
            PasswordChar = v.Secret ? '•' : '\0',
        };
        AutomationProperties.SetName(initialBox, "Variable initial value");
        initialBox.TextChanged += (_, _) =>
        {
            v.EditInitial(initialBox.Text ?? "");
            valBox.Text = v.Value;
        };
        Grid.SetColumn(initialBox, 2);

        var secretCheck = new CheckBox
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsChecked = v.Secret,
        };
        AutomationProperties.SetName(secretCheck, "Secret");
        secretCheck.IsCheckedChanged += (_, _) =>
        {
            v.Secret = secretCheck.IsChecked ?? false;
            valBox.PasswordChar = initialBox.PasswordChar = v.Secret ? '•' : '\0';
        };
        Grid.SetColumn(secretCheck, 4);

        var descBox = new TextBox
        {
            Text = v.Description,
            Watermark = "Description",
            Margin = new Thickness(2, 0),
        };
        AutomationProperties.SetName(descBox, "Variable description");
        descBox.TextChanged += (_, _) => v.Description = descBox.Text ?? "";
        Grid.SetColumn(descBox, 5);

        var deleteBtn = new Button
        {
            Content = new Icon { Data = Application.Current?.FindResource("CloseIcon") as Geometry, Width = 12, Height = 12 },
            Classes = { "quiet" },
            Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(deleteBtn, "Delete variable");
        AutomationProperties.SetName(deleteBtn, "Delete variable");
        deleteBtn[!Button.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding();
        deleteBtn.Click += (_, _) => ItemsSource?.Remove(v);
        Grid.SetColumn(deleteBtn, 6);

        grid.Children.AddRange(new Control[] { check, keyBox, initialBox, valBox, secretCheck, descBox, deleteBtn });
        return grid;
    }
}
