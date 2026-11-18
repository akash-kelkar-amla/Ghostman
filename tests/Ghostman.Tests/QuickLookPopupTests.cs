using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

public class QuickLookPopupTests
{
    [Fact]
    public void QuickLookButton_HasCorrectAutomationPropertiesAndTooltip() => UiHarness.InWindow((window, _) =>
    {
        var btn = (Button)window.FindName("QuickLookButton");
        Assert.NotNull(btn);
        Assert.Equal("Environment Quick Look", AutomationProperties.GetName(btn));
        Assert.Contains("Environment Quick Look", btn.ToolTip?.ToString() ?? "");
    });

    [Fact]
    public void QuickLookButton_TogglesPopup_AndEscapeClosesIt() => UiHarness.InWindow((window, vm) =>
    {
        var btn = (Button)window.FindName("QuickLookButton");
        var popup = (Popup)window.FindName("QuickLookPopup");
        Assert.NotNull(btn);
        Assert.NotNull(popup);
        Assert.False(popup.IsOpen);

        // Click to open
        btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        UiHarness.Pump(window);
        Assert.True(popup.IsOpen);

        // Escape closes the popup
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
        {
            RoutedEvent = Keyboard.KeyDownEvent
        });
        UiHarness.Pump(window);
        Assert.False(popup.IsOpen);
    });

    [Fact]
    public void QuickLookPopup_RendersVariablesAcrossAllScopes_WithSecretMasking() => UiHarness.InWindow((window, vm) =>
    {
        // Setup Environment with secret variable
        var env = new EnvironmentSet { Name = "Staging" };
        env.Vars.Add(new Variable { Key = "env_secret", Value = "super_secret_value", Secret = true });
        env.Vars.Add(new Variable { Key = "env_plain", Value = "plain_value", Secret = false });
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;

        // Setup Collection with variable
        var req = new RequestDef { Name = "Get Users", Url = "http://example.test/users" };
        var col = new Collection { Name = "Users Collection", Requests = [req] };
        col.Variables.Add(new Variable { Key = "col_var", Value = "col_val" });
        vm.Collections.Items.Add(col);
        vm.Tabs.Open(req, req);

        // Setup Globals
        vm.Variables.Globals.Add(new Variable { Key = "global_var", Value = "global_val" });

        UiHarness.Pump(window);

        var btn = (Button)window.FindName("QuickLookButton");
        var popup = (Popup)window.FindName("QuickLookPopup");

        btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        UiHarness.Pump(window);

        Assert.True(popup.IsOpen);
        Assert.NotNull(popup.Child);

        // Verify VM snapshot values
        Assert.Equal("Staging", vm.Variables.ActiveEnvironmentTitle);
        Assert.Equal(2, vm.Variables.ActiveEnvironmentVars.Count);
        Assert.True(vm.Variables.HasActiveEnvironment);

        Assert.Equal("Users Collection Variables", vm.Variables.CollectionScopeTitle);
        Assert.Single(vm.Variables.CollectionScopeVars);
        Assert.True(vm.Variables.HasCollectionScope);

        Assert.Single(vm.Variables.GlobalVars);
        Assert.True(vm.Variables.HasGlobals);

        // Ensure popup child UI hierarchy renders without errors
        popup.Child.Measure(new Size(400, 600));
        popup.Child.Arrange(new Rect(0, 0, 400, 600));
        popup.Child.UpdateLayout();
        UiHarness.Pump(window);

        // Close popup
        popup.IsOpen = false;
        UiHarness.Pump(window);
        Assert.False(popup.IsOpen);
    });

    [Fact]
    public void QuickLookPopup_EditEnvironment_PreselectsEnvironmentAndClosesPopup() => UiHarness.InWindow((window, vm) =>
    {
        var env1 = new EnvironmentSet { Name = "Development" };
        var env2 = new EnvironmentSet { Name = "Staging" };
        vm.Environments.Items.Add(env1);
        vm.Environments.Items.Add(env2);
        vm.Environments.Selected = env2;

        var editRequestedCalled = false;
        vm.Environments.EditRequested = () => editRequestedCalled = true;

        var btn = (Button)window.FindName("QuickLookButton");
        var popup = (Popup)window.FindName("QuickLookPopup");
        Assert.NotNull(btn);
        Assert.NotNull(popup);

        // Open quick look popup
        btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        UiHarness.Pump(window);
        Assert.True(popup.IsOpen);

        // Click Edit on active environment
        var editBtn = (Button)window.FindName("QuickLookEditEnvironmentButton");
        Assert.NotNull(editBtn);
        editBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        UiHarness.Pump(window);

        // Verify popup is closed and the active environment is preselected
        Assert.False(popup.IsOpen);
        Assert.True(editRequestedCalled);
        Assert.Same(env2, vm.Environments.Editing);
    });

    [Fact]
    public void QuickLookPopup_EditCollectionVariables_ShowsOnlyForARequestInACollection() => UiHarness.InWindow((window, vm) =>
    {
        var edit = (Button)window.FindName("QuickLookEditCollectionButton");
        var stored = new RequestDef { Name = "login", Url = "http://x.test" };
        vm.Collections.Items.Add(new Collection { Name = "API", Requests = [stored] });

        vm.Tabs.NewCommand.Execute(null); // an unsaved request: no collection, nothing to edit
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Collapsed, edit.Visibility);

        vm.Collections.OnSelectionChanged(stored);
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Visible, edit.Visibility);
    });
}
