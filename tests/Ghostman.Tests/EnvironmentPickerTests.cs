using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>The sidebar environment picker says what it is and what is active, instead of a bare name or a blank box.</summary>
public class EnvironmentPickerTests
{
    [Fact]
    public void Picker_reads_No_environment_until_one_is_chosen() => UiHarness.InWindow((window, vm) =>
    {
        var hint = (TextBlock)window.FindName("NoEnvironmentHint");
        vm.Environments.Selected = null;
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Visible, hint.Visibility);

        var env = new EnvironmentSet { Name = "Staging" };
        env.Vars.Add(new Variable { Key = "host", Value = "x" });
        vm.Environments.Items.Add(env);
        vm.Environments.Selected = env;
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Collapsed, hint.Visibility);
    });

    [Fact]
    public void Picker_and_manage_button_explain_themselves() => UiHarness.InWindow((window, _) =>
    {
        var picker = (ComboBox)window.FindName("EnvironmentPicker");
        Assert.Equal("Active environment", AutomationProperties.GetName(picker));
        Assert.Contains("Manage environments", AutomationProperties.GetName((Button)window.FindName("EditEnvironmentButton")));
    });
}
