using System;
using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

public enum KeyValueGridKind
{
    Standard,
    Headers,
    PathVariables,
    FormData,
    /// <summary>Form fields that are always files: the uploads of a GraphQL request (ADR 0094).</summary>
    Files
}

/// <summary>
/// An ItemsControl-based key-value grid for Params, Headers, Path Variables, UrlEncoded, and FormData (ADR 0060).
/// </summary>
public class KeyValueGrid : UserControl
{
    public static readonly StyledProperty<KeyValueGridKind> KindProperty =
        AvaloniaProperty.Register<KeyValueGrid, KeyValueGridKind>(nameof(Kind), KeyValueGridKind.Standard);

    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<KeyValueGrid, IEnumerable?>(nameof(ItemsSource));

    public static readonly StyledProperty<string> AddTextProperty =
        AvaloniaProperty.Register<KeyValueGrid, string>(nameof(AddText), "+ Add");

    public KeyValueGridKind Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public string AddText
    {
        get => GetValue(AddTextProperty);
        set => SetValue(AddTextProperty, value);
    }

    readonly StackPanel rowsPanel = new();
    readonly Button addButton = new()
    {
        Classes = { "quiet" },
        Margin = new Thickness(0, 4, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Left
    };
    readonly Grid headerGrid = new();

    static KeyValueGrid()
    {
        ItemsSourceProperty.Changed.AddClassHandler<KeyValueGrid>((g, e) => g.OnItemsSourceChanged(e.OldValue as IEnumerable, e.NewValue as IEnumerable));
        KindProperty.Changed.AddClassHandler<KeyValueGrid>((g, _) => g.Rebuild());
        AddTextProperty.Changed.AddClassHandler<KeyValueGrid>((g, e) => g.addButton.Content = e.NewValue as string);
    }

    public KeyValueGrid()
    {
        addButton.Content = AddText;
        addButton[!Button.ForegroundProperty] = this.GetResourceObservable("AccentBrush").ToBinding();
        addButton.Click += (_, _) => AddRow();

        var mainStack = new StackPanel
        {
            Children =
            {
                Ruled(headerGrid, 30),
                rowsPanel,
                addButton
            }
        };

        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = mainStack
        };

        Rebuild();
    }

    void OnItemsSourceChanged(IEnumerable? oldItems, IEnumerable? newItems)
    {
        if (oldItems is INotifyCollectionChanged oldNotify)
            oldNotify.CollectionChanged -= OnCollectionChanged;

        if (newItems is INotifyCollectionChanged newNotify)
            newNotify.CollectionChanged += OnCollectionChanged;

        RebuildRows();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildRows();

    void Rebuild()
    {
        BuildHeader();
        addButton.IsVisible = Kind != KeyValueGridKind.PathVariables;
        RebuildRows();
    }

    void BuildHeader()
    {
        headerGrid.Children.Clear();
        headerGrid.ColumnDefinitions.Clear();

        TextBlock Col(string title) => new()
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            [!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding(),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0)
        };

        if (Kind == KeyValueGridKind.PathVariables)
        {
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(2.0, GridUnitType.Star));
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));

            var key = Col("Key"); Grid.SetColumn(key, 0); headerGrid.Children.Add(key);
            var val = Col("Value"); Grid.SetColumn(val, 1); headerGrid.Children.Add(val);
            var desc = Col("Description"); Grid.SetColumn(desc, 2); headerGrid.Children.Add(desc);
        }
        else if (Kind is KeyValueGridKind.FormData or KeyValueGridKind.Files)
        {
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));  // Checkbox
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));  // Key
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(Kind == KeyValueGridKind.Files ? 0 : 36, GridUnitType.Pixel));  // File checkbox
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(2.0, GridUnitType.Star));  // Value
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(32, GridUnitType.Pixel));  // Browse button
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));  // Description
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));  // Delete

            var key = Col(Kind == KeyValueGridKind.Files ? "Variable" : "Key"); Grid.SetColumn(key, 1); headerGrid.Children.Add(key);
            var file = Col("File"); file.IsVisible = Kind != KeyValueGridKind.Files; Grid.SetColumn(file, 2); headerGrid.Children.Add(file);
            var val = Col(Kind == KeyValueGridKind.Files ? "File path" : "Value / file path"); Grid.SetColumn(val, 3); headerGrid.Children.Add(val);
            var desc = Col("Description"); Grid.SetColumn(desc, 5); headerGrid.Children.Add(desc);
        }
        else
        {
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));  // Checkbox
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));  // Key
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(2.0, GridUnitType.Star));  // Value
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));  // Description
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));  // Delete

            var key = Col("Key"); Grid.SetColumn(key, 1); headerGrid.Children.Add(key);
            var val = Col("Value"); Grid.SetColumn(val, 2); headerGrid.Children.Add(val);
            var desc = Col("Description"); Grid.SetColumn(desc, 3); headerGrid.Children.Add(desc);
        }
    }

    void RebuildRows()
    {
        rowsPanel.Children.Clear();
        if (ItemsSource == null) return;

        foreach (var item in ItemsSource)
        {
            if (item is KeyValue kv)
                rowsPanel.Children.Add(Ruled(CreateRow(kv), 34));
        }
    }

    /// <summary>A table line (WPF's DataGrid look): a hairline under the row, cells borderless until hovered or focused (Styles.axaml).</summary>
    Border Ruled(Control row, double height)
    {
        var line = new Border { Child = row, MinHeight = height, BorderThickness = new Thickness(0, 0, 0, 1) };
        line[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderBrushX").ToBinding();
        return line;
    }

    Control CreateRow(KeyValue item)
    {
        var rowGrid = new Grid { DataContext = item };

        if (Kind == KeyValueGridKind.PathVariables)
        {
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(2.0, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));

            var keyBlock = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0),
                FontWeight = FontWeight.SemiBold
            };
            keyBlock.Bind(TextBlock.TextProperty, new Binding(nameof(KeyValue.Key)));
            Grid.SetColumn(keyBlock, 0);
            rowGrid.Children.Add(keyBlock);

            var valBox = new VariableTextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = "Value"
            };
            valBox.Bind(TextBox.TextProperty, new Binding(nameof(KeyValue.Value)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(valBox, 1);
            rowGrid.Children.Add(valBox);

            var descBox = new TextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = "Description"
            };
            descBox.Bind(TextBox.TextProperty, new Binding(nameof(KeyValue.Description)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(descBox, 2);
            rowGrid.Children.Add(descBox);
        }
        else if (Kind is KeyValueGridKind.FormData or KeyValueGridKind.Files && item is FormField formField)
        {
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(Kind == KeyValueGridKind.Files ? 0 : 36, GridUnitType.Pixel));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(2.0, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(32, GridUnitType.Pixel));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));

            var check = new CheckBox { Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, "Enable row");
            check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(FormField.Enabled)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(check, 0);
            rowGrid.Children.Add(check);

            var keyBox = new VariableTextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = "Key"
            };
            AutomationProperties.SetName(keyBox, "Key");
            keyBox.Bind(TextBox.TextProperty, new Binding(nameof(FormField.Key)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(keyBox, 1);
            rowGrid.Children.Add(keyBox);

            var fileCheck = new CheckBox
            {
                IsVisible = Kind != KeyValueGridKind.Files,
                Margin = new Thickness(2, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(fileCheck, "File row");
            ToolTip.SetTip(fileCheck, "File upload");
            fileCheck.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(FormField.IsFile)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(fileCheck, 2);
            rowGrid.Children.Add(fileCheck);

            var valBox = new VariableTextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = Kind == KeyValueGridKind.Files ? "File path" : "Value or file path"
            };
            AutomationProperties.SetName(valBox, "Value");
            valBox.Bind(TextBox.TextProperty, new Binding(nameof(FormField.Value)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(valBox, 3);
            rowGrid.Children.Add(valBox);

            var browseBtn = new Button
            {
                Classes = { "quiet" },
                Content = "...",
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(browseBtn, "Browse for file");
            ToolTip.SetTip(browseBtn, "Browse for file(s)");
            browseBtn.Click += async (_, _) => await BrowseFiles(formField);
            Grid.SetColumn(browseBtn, 4);
            rowGrid.Children.Add(browseBtn);

            var descBox = new TextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = "Description"
            };
            AutomationProperties.SetName(descBox, "Description");
            descBox.Bind(TextBox.TextProperty, new Binding(nameof(FormField.Description)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(descBox, 5);
            rowGrid.Children.Add(descBox);

            var delBtn = new Button
            {
                Classes = { "quiet" },
                Content = new Icon { Data = Application.Current?.FindResource("CloseIcon") as Geometry, Width = 12, Height = 12 },
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(delBtn, "Delete row");
            ToolTip.SetTip(delBtn, "Delete row");
            delBtn.Click += (_, _) => RemoveRow(formField);
            Grid.SetColumn(delBtn, 6);
            rowGrid.Children.Add(delBtn);
        }
        else
        {
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(2.0, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(1.5, GridUnitType.Star));
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition(28, GridUnitType.Pixel));

            var check = new CheckBox { Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, "Enable row");
            check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(KeyValue.Enabled)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(check, 0);
            rowGrid.Children.Add(check);

            var keyBox = new VariableTextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = "Key",
                OffersHeaderNames = Kind == KeyValueGridKind.Headers
            };
            AutomationProperties.SetName(keyBox, "Key");
            keyBox.Bind(TextBox.TextProperty, new Binding(nameof(KeyValue.Key)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(keyBox, 1);
            rowGrid.Children.Add(keyBox);

            var valBox = new VariableTextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = "Value"
            };
            AutomationProperties.SetName(valBox, "Value");
            valBox.Bind(TextBox.TextProperty, new Binding(nameof(KeyValue.Value)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(valBox, 2);
            rowGrid.Children.Add(valBox);

            var descBox = new TextBox
            {
                Margin = new Thickness(2, 0),
                Watermark = "Description"
            };
            AutomationProperties.SetName(descBox, "Description");
            descBox.Bind(TextBox.TextProperty, new Binding(nameof(KeyValue.Description)) { Mode = BindingMode.TwoWay });
            Grid.SetColumn(descBox, 3);
            rowGrid.Children.Add(descBox);

            var delBtn = new Button
            {
                Classes = { "quiet" },
                Content = new Icon { Data = Application.Current?.FindResource("CloseIcon") as Geometry, Width = 12, Height = 12 },
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(delBtn, "Delete row");
            ToolTip.SetTip(delBtn, "Delete row");
            delBtn.Click += (_, _) => RemoveRow(item);
            Grid.SetColumn(delBtn, 4);
            rowGrid.Children.Add(delBtn);
        }

        return rowGrid;
    }

    void AddRow()
    {
        if (ItemsSource is ObservableCollection<FormField> forms)
        {
            forms.Add(new FormField { Enabled = true, Key = "", Value = "", IsFile = Kind == KeyValueGridKind.Files });
        }
        else if (ItemsSource is ObservableCollection<KeyValue> kvs)
        {
            kvs.Add(new KeyValue { Enabled = true, Key = "", Value = "" });
        }
    }

    void RemoveRow(KeyValue item)
    {
        if (ItemsSource is IList list)
            list.Remove(item);
    }

    async Task BrowseFiles(FormField field)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider == null) return;

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose files to upload",
            AllowMultiple = Kind != KeyValueGridKind.Files   // each file of a GraphQL upload names its own variable
        });

        if (files is { Count: > 0 } && ItemsSource is ObservableCollection<FormField> forms)
        {
            // Only files chosen here may be uploaded (ADR 0084).
            (this.FindAncestorOfType<RequestWorkspaceView>()?.DataContext as MainViewModel)?.AllowChosenFiles(files.Select(f => f.Path.LocalPath));
            var localPath = files[0].Path.LocalPath;
            field.Value = localPath;
            field.IsFile = true;

            var idx = forms.IndexOf(field);
            var next = idx >= 0 ? idx + 1 : forms.Count;
            foreach (var file in files.Skip(1))
            {
                forms.Insert(next++, new FormField
                {
                    Key = field.Key,
                    Value = file.Path.LocalPath,
                    IsFile = true,
                    Enabled = field.Enabled
                });
            }
        }
    }
}
