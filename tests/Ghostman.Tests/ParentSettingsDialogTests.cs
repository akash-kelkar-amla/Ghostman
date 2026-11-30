using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;
using Ghostman.ViewModels;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>The window side of ADR 0036: the collection/folder dialog reuses the auth fields, script boxes and variables grid.</summary>
public class ParentSettingsDialogTests
{
    static void InDialog(IRequestParent target, Action<ParentSettingsDialog, ParentSettingsViewModel> test) => UiHarness.InWindow((_, main) =>
    {
        var vm = new ParentSettingsViewModel(target, main.Variables);
        var dialog = new ParentSettingsDialog(vm) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = 0, ShowInTaskbar = false };
        dialog.Show();
        try
        {
            UiHarness.Pump(dialog);
            test(dialog, vm);
        }
        finally { dialog.Close(); }
    });

    static FrameworkElement Auth(ParentSettingsDialog d) => (FrameworkElement)d.FindName("ParentAuth");

    static ComboBox Picker(ParentSettingsDialog d) => (ComboBox)Auth(d).FindName("AuthTypePicker");

    [Fact]
    public void Collection_OffersNoInherit_AndShowsItsVariables() => InDialog(new Collection { Name = "Shop", Variables = [new Variable { Key = "base", Value = "http://x.test" }] }, (d, _) =>
    {
        Assert.Equal("Collection \"Shop\"", d.Title);
        Assert.DoesNotContain(AuthType.Inherit, Picker(d).Items.Cast<AuthType>());
        Assert.Equal(AuthType.None, Picker(d).SelectedItem);
        Assert.Equal(Visibility.Visible, ((TabItem)d.FindName("ParentVariablesTab")).Visibility);
        Assert.Single((System.Collections.IEnumerable)((FrameworkElement)d.FindName("ParentVariables")).DataContext);
    });

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    [Fact]
    public void VariableRow_DeleteButton_RemovesThatVariable_AndTheNewRowHasNone()
    {
        var collection = new Collection { Name = "Shop", Variables = [new Variable { Key = "keep", Value = "1" }, new Variable { Key = "drop", Value = "2" }] };
        InDialog(collection, (d, _) =>
        {
            ((TabItem)d.FindName("ParentVariablesTab")).IsSelected = true;
            UiHarness.Pump(d);
            var buttons = Descendants<Button>((DependencyObject)d.FindName("ParentVariables"))
                .Where(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Delete variable").ToList();
            Assert.Equal(3, buttons.Count);   // two variables and the empty row for a new one
            Assert.Equal(2, buttons.Count(b => b.Visibility == Visibility.Visible));

            buttons.Single(b => b.DataContext is Variable { Key: "drop" }).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiHarness.Pump(d);
        });

        Assert.Equal(["keep"], collection.Variables.Select(v => v.Key));
    }

    [Fact]
    public void Folder_StartsAtInherit_AndHasNoVariablesTab() => InDialog(new Folder { Name = "Admin" }, (d, _) =>
    {
        Assert.Equal("Folder \"Admin\"", d.Title);
        Assert.Equal(AuthType.Inherit, Picker(d).SelectedItem);
        Assert.Equal(Visibility.Collapsed, ((TabItem)d.FindName("ParentVariablesTab")).Visibility);
    });

    [Fact]
    public void PickingAnAuthTypeAndTypingAScript_ReachTheTargetWhenApplied()
    {
        var folder = new Folder { Name = "Admin" };
        InDialog(folder, (d, vm) =>
        {
            Picker(d).SelectedItem = AuthType.Bearer;
            ((TextBox)Auth(d).FindName("AuthTokenBox")).Text = "t-1";
            ((TabItem)d.FindName("ParentPreRequestTab")).IsSelected = true;
            UiHarness.Pump(d);
            var preBox = (CodeEditor)d.FindName("ParentPreRequestBox");
            preBox.Text = "var a = 1;";
            UiHarness.Pump(d);

            Assert.Equal(Visibility.Visible, ((FrameworkElement)Auth(d).FindName("BearerSection")).Visibility);
            Assert.NotNull(preBox.ColouredText);
            vm.Apply();
        });

        Assert.Equal((AuthType.Bearer, "t-1", "var a = 1;"), (folder.Auth!.Type, folder.Auth.Token, folder.PreRequestScript));
    }

    [Fact]
    public void TreeMenu_DoesNotOfferAuthOrScriptsMenuItems() => UiHarness.InWindow((w, _) =>
    {
        var menu = (ContextMenu)((Style)w.FindResource("PlainNode")).Setters.OfType<Setter>().Single(s => s.Property == FrameworkElement.ContextMenuProperty).Value;

        var headers = menu.Items.OfType<MenuItem>().Select(i => i.Header).ToList();

        Assert.DoesNotContain("Auth, scripts, variables...", headers);
        Assert.DoesNotContain("Auth and scripts...", headers);
        Assert.DoesNotContain("Variables...", headers);
    });

    [Fact]
    public void ClickingFolder_OpensParentSettingsTabInMainWindow() => UiHarness.InWindow((w, vm) =>
    {
        var col = new Collection { Name = "Shop" };
        var folder = col.AddFolder("Admin");
        vm.Collections.Items.Add(col);

        vm.Collections.OnSelectionChanged(folder);
        UiHarness.Pump(w);

        Assert.True(vm.Tabs.Selected.IsParentSettings);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)w.FindName("ParentSettingsTabView")).Visibility);
        Assert.Equal(Visibility.Visible, ((FrameworkElement)w.FindName("TabStrip")).Visibility);
    });
}
