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

    /// <summary>The columns of a grid kind and the title over each; the cells of <see cref="CreateRow"/> follow the same order.</summary>
    static (string Columns, string?[] Titles) Layout(KeyValueGridKind kind) => kind switch
    {
        KeyValueGridKind.PathVariables => ("1.5*,2*,1.5*", ["Key", "Value", "Description"]),
        KeyValueGridKind.FormData => ("28,1.5*,36,2*,32,1.5*,28", [null, "Key", "File", "Value / file path", null, "Description", null]),
        KeyValueGridKind.Files => ("28,1.5*,2*,32,1.5*,28", [null, "Variable", "File path", null, "Description", null]),
        _ => ("28,1.5*,2*,1.5*,28", [null, "Key", "Value", "Description", null]),
    };

    void BuildHeader()
    {
        var (columns, titles) = Layout(Kind);
        headerGrid.Children.Clear();
        headerGrid.ColumnDefinitions = new ColumnDefinitions(columns);

        for (var i = 0; i < titles.Length; i++)
        {
            if (titles[i] == null) continue;
            var title = new TextBlock
            {
                Text = titles[i],
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                [!TextBlock.ForegroundProperty] = this.GetResourceObservable("MutedBrush").ToBinding(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0)
            };
            // A title wider than its fixed column ("File" in a wide font) would widen it and push the later titles off their cells.
            if (headerGrid.ColumnDefinitions[i].Width is { IsAbsolute: true, Value: var width })
            {
                title.Margin = new Thickness(8, 0, 0, 0);
                title.MaxWidth = width - 8;
            }
            Grid.SetColumn(title, i);
            headerGrid.Children.Add(title);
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
    internal static Border Ruled(Control row, double height)
    {
        var line = new Border { Child = row, MinHeight = height, BorderThickness = new Thickness(0, 0, 0, 1) };
        line[!Border.BorderBrushProperty] = line.GetResourceObservable("BorderBrushX").ToBinding();
        return line;
    }

    Control CreateRow(KeyValue item)
    {
        var isForm = Kind is KeyValueGridKind.FormData or KeyValueGridKind.Files;
        var file = isForm ? item as FormField : null;
        var kind = isForm && file == null ? KeyValueGridKind.Standard : Kind;

        var value = Box(new VariableTextBox(), "Value", nameof(KeyValue.Value));
        var description = Box(new TextBox(), "Description", nameof(KeyValue.Description));
        if (kind == KeyValueGridKind.PathVariables)
        {
            var name = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), FontWeight = FontWeight.SemiBold };
            name.Bind(TextBlock.TextProperty, new Binding(nameof(KeyValue.Key)));
            return Row(name, value, description);
        }

        var enabled = Check("Enable row", nameof(KeyValue.Enabled));
        var key = Box(new VariableTextBox { OffersHeaderNames = kind == KeyValueGridKind.Headers }, "Key", nameof(KeyValue.Key));
        var delete = QuietButton("Delete row", new Icon { Data = Application.Current?.FindResource("CloseIcon") as Geometry, Width = 12, Height = 12 }, 24);
        delete.Click += (_, _) => RemoveRow(item);
        if (file == null) return Row(enabled, key, value, description, delete);

        var browse = QuietButton("Browse for file", "...", 28);
        ToolTip.SetTip(browse, "Browse for file(s)");
        browse.Click += async (_, _) => await BrowseFiles(file);
        if (kind == KeyValueGridKind.Files)
        {
            value.Watermark = "File path";
            return Row(enabled, key, value, browse, description, delete);
        }

        value.Watermark = "Value or file path";
        var isFile = Check("File row", nameof(FormField.IsFile));
        ToolTip.SetTip(isFile, "File upload");
        return Row(enabled, key, isFile, value, browse, description, delete);

        Grid Row(params Control[] cells)
        {
            var row = new Grid { DataContext = item, ColumnDefinitions = new ColumnDefinitions(Layout(kind).Columns) };
            for (var i = 0; i < cells.Length; i++) Grid.SetColumn(cells[i], i);
            row.Children.AddRange(cells);
            return row;
        }
    }

    static CheckBox Check(string name, string property)
    {
        var check = new CheckBox { Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(check, name);
        check.Bind(ToggleButton.IsCheckedProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return check;
    }

    static TextBox Box(TextBox box, string name, string property)
    {
        box.Margin = new Thickness(2, 0);
        box.Watermark = name;
        AutomationProperties.SetName(box, name);
        box.Bind(TextBox.TextProperty, new Binding(property) { Mode = BindingMode.TwoWay });
        return box;
    }

    static Button QuietButton(string name, object content, double size)
    {
        var button = new Button
        {
            Classes = { "quiet" },
            Content = content,
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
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
