using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Dialog asking for request name and target collection / folder (ADR 0060).
/// </summary>
public sealed class SaveRequestDialog : DialogWindow
{
    bool confirmed;
    readonly SaveRequestViewModel vm;

    public SaveRequestDialog(SaveRequestViewModel vm)
    {
        this.vm = vm;
        DataContext = vm;
        Title = "Save request";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        CanMaximize = false;
        this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();

        var nameLabel = new TextBlock { Text = "Request name", Margin = new Thickness(0, 0, 0, 4), FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var nameBox = new TextBox { Name = "NameBox" };
        AutomationProperties.SetName(nameBox, "Request name");
        nameBox.Bind(TextBox.TextProperty, new Binding(nameof(SaveRequestViewModel.Name)) { Mode = BindingMode.TwoWay });

        var nameError = ErrorText("NameError");
        nameError.Bind(TextBlock.TextProperty, new Binding(nameof(SaveRequestViewModel.NameError)));

        var colLabel = new TextBlock { Text = "Save to collection", Margin = new Thickness(0, 12, 0, 4), FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var colList = new ListBox { Name = "CollectionList", Height = 120, Margin = new Thickness(0, 0, 0, 12) };
        AutomationProperties.SetName(colList, "Collection");
        colList.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(SaveRequestViewModel.Collections)));
        colList.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(SaveRequestViewModel.SelectedCollection)) { Mode = BindingMode.TwoWay });
        colList.ItemTemplate = new FuncDataTemplate<Collection>((c, _) =>
            new TextBlock { Text = c?.Name ?? "", VerticalAlignment = VerticalAlignment.Center });

        var folderLabel = new TextBlock { Text = "Folder", Margin = new Thickness(0, 0, 0, 4), FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var folderPicker = new ComboBox { Name = "FolderPicker", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 12) };
        AutomationProperties.SetName(folderPicker, "Folder");
        folderPicker.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(SaveRequestViewModel.FolderChoices)));
        folderPicker.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(SaveRequestViewModel.SelectedFolder)) { Mode = BindingMode.TwoWay });
        folderPicker.Bind(InputElement.IsEnabledProperty, new Binding(nameof(SaveRequestViewModel.CanPickFolder)));
        folderPicker.ItemTemplate = new FuncDataTemplate<FolderChoice>((f, _) =>
            new TextBlock { Text = f?.Label ?? "", VerticalAlignment = VerticalAlignment.Center });

        var newColLabel = new TextBlock { Text = "Or create a new collection (used instead of the selection)", Margin = new Thickness(0, 0, 0, 4), FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var newColBox = new TextBox { Name = "NewCollectionBox" };
        AutomationProperties.SetName(newColBox, "New collection name");
        newColBox.Bind(TextBox.TextProperty, new Binding(nameof(SaveRequestViewModel.NewCollectionName)) { Mode = BindingMode.TwoWay });

        var collectionError = ErrorText("CollectionError");
        collectionError.Bind(TextBlock.TextProperty, new Binding(nameof(SaveRequestViewModel.CollectionError)));

        var saveButton = new Button
        {
            Name = "SaveButton",
            Content = "Save",
            MinWidth = 64,
            IsDefault = true,
            Classes = { "accent" },
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        saveButton.Click += (_, _) =>
        {
            if (vm.Validate())
            {
                confirmed = true;
                Close();
            }
            else (vm.NameError != "" ? nameBox : newColBox).Focus();
        };

        var cancelButton = new Button
        {
            Name = "CancelButton",
            Content = "Cancel",
            MinWidth = 64,
            IsCancel = true,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        cancelButton.Click += (_, _) => { confirmed = false; Close(); };

        var buttonBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0),
            Children = { saveButton, cancelButton }
        };

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                nameLabel, nameBox, nameError,
                colLabel, colList,
                folderLabel, folderPicker,
                newColLabel, newColBox, collectionError,
                buttonBar
            }
        };

        Opened += (_, _) => nameBox.Focus();
    }

    public static async Task<bool> Show(Window owner, SaveRequestViewModel vm)
    {
        var dialog = new SaveRequestDialog(vm);
        await dialog.ShowDialog(owner);
        return dialog.confirmed;
    }
}
