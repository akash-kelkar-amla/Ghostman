using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class EnvironmentsViewModelTests
{
    static EnvironmentsViewModel Vm(string active = "local") =>
        new(new ObservableCollection<EnvironmentSet> { new() { Name = "local" } }, active);

    [Fact]
    public void Preselects_the_active_environment_by_name() => Assert.Equal("local", Vm().Selected?.Name);

    [Fact]
    public void Adding_in_the_dialog_does_not_change_the_active_environment()
    {
        var vm = Vm();
        vm.NewName = " staging ";

        vm.AddCommand.Execute(null);

        Assert.Equal("local", vm.Selected!.Name);
        Assert.Equal("staging", vm.Editing!.Name);
    }

    [Fact]
    public void Removing_the_active_environment_clears_the_selection()
    {
        var vm = Vm();
        vm.Editing = vm.Selected;

        vm.RemoveCommand.Execute(null);

        Assert.Null(vm.Selected);
        Assert.Empty(vm.Items);
    }
}
