using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class EnvironmentsViewModelTests
{
    static EnvironmentsViewModel Vm() =>
        new(new ObservableCollection<EnvironmentSet> { new() { Id = "local-id", Name = "local" } }, "local-id");

    [Fact]
    public void Preselects_the_active_environment_by_id() => Assert.Equal("local", Vm().Selected?.Name);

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

    [Fact]
    public void New_environment_asks_for_name_adds_and_opens_editor()
    {
        var vm = Vm();
        var editRequested = false;
        vm.EditRequested += () => editRequested = true;
        vm.AskEnvironmentName = () => Task.FromResult<string?>(" staging ");

        vm.NewEnvironmentCommand.Execute(null);

        Assert.Equal("local", vm.Selected!.Name);
        Assert.Equal("staging", vm.Editing!.Name);
        Assert.Equal(2, vm.Items.Count);
        Assert.True(editRequested);
    }

    [Fact]
    public void New_environment_deduplicates_name_if_already_taken()
    {
        var vm = Vm();
        vm.AskEnvironmentName = () => Task.FromResult<string?>("local");

        vm.NewEnvironmentCommand.Execute(null);

        Assert.Equal("local (2)", vm.Editing!.Name);
    }

    [Fact]
    public void New_environment_cancelled_or_blank_does_nothing()
    {
        var vm = Vm();
        var editRequested = false;
        vm.EditRequested += () => editRequested = true;
        vm.AskEnvironmentName = () => Task.FromResult<string?>("   ");

        vm.NewEnvironmentCommand.Execute(null);

        Assert.Single(vm.Items);
        Assert.False(editRequested);
    }

    [Fact]
    public void Rename_changes_environment_name_and_keeps_unique()
    {
        var vm = Vm();
        var env2 = new EnvironmentSet { Name = "staging" };
        vm.Items.Add(env2);
        vm.Editing = env2;

        vm.AskRename = current => Task.FromResult<string?>("local");
        vm.RenameCommand.Execute(null);

        Assert.Equal("local (2)", env2.Name);
    }

    [Fact]
    public void Rename_with_parameter_renames_target_environment()
    {
        var vm = Vm();
        var target = vm.Items[0];
        vm.Editing = null;

        vm.AskRename = current => Task.FromResult<string?>("dev");
        vm.RenameCommand.Execute(target);

        Assert.Equal("dev", target.Name);
    }

    [Fact]
    public void Rename_cancelled_or_unchanged_leaves_name_intact()
    {
        var vm = Vm();
        var env = vm.Items[0];
        vm.Editing = env;

        vm.AskRename = current => Task.FromResult<string?>(null);
        vm.RenameCommand.Execute(null);

        Assert.Equal("local", env.Name);
    }

    [Fact]
    public void Delete_command_removes_editing_or_target_environment()
    {
        var vm = Vm();
        var env2 = new EnvironmentSet { Name = "staging" };
        vm.Items.Add(env2);
        vm.Editing = env2;

        vm.DeleteCommand.Execute(null);

        Assert.Single(vm.Items);
        Assert.Null(vm.Editing);

        vm.DeleteCommand.Execute(vm.Items[0]);
        Assert.Empty(vm.Items);
        Assert.Null(vm.Selected);
    }

    [Fact]
    public void Deleting_environment_cancelled_leaves_environment_intact()
    {
        var vm = Vm();
        var env = vm.Items[0];
        vm.Editing = env;
        EnvironmentSet? prompted = null;
        vm.ConfirmDelete = e => { prompted = e; return Task.FromResult(false); };

        vm.DeleteCommand.Execute(null);

        Assert.Same(env, prompted);
        Assert.Single(vm.Items);
        Assert.Same(env, vm.Editing);
    }

    [Fact]
    public void Deleting_environment_confirmed_removes_environment()
    {
        var vm = Vm();
        var env = vm.Items[0];
        vm.Editing = env;
        vm.ConfirmDelete = _ => Task.FromResult(true);

        vm.DeleteCommand.Execute(null);

        Assert.Empty(vm.Items);
        Assert.Null(vm.Editing);
    }

    [Fact]
    public void Deleting_environment_target_parameter_cancelled_leaves_target_intact()
    {
        var vm = Vm();
        var env2 = new EnvironmentSet { Name = "staging" };
        vm.Items.Add(env2);
        vm.ConfirmDelete = _ => Task.FromResult(false);

        vm.DeleteCommand.Execute(env2);

        Assert.Equal(2, vm.Items.Count);
        Assert.Contains(env2, vm.Items);
    }

    [Fact]
    public void Deleting_environment_target_parameter_confirmed_removes_target()
    {
        var vm = Vm();
        var env2 = new EnvironmentSet { Name = "staging" };
        vm.Items.Add(env2);
        vm.ConfirmDelete = _ => Task.FromResult(true);

        vm.DeleteCommand.Execute(env2);

        Assert.Single(vm.Items);
        Assert.DoesNotContain(env2, vm.Items);
    }

    [Fact]
    public void Export_command_with_target_parameter_exports_target()
    {
        var vm = Vm();
        var env2 = new EnvironmentSet { Name = "staging" };
        vm.Items.Add(env2);
        vm.Editing = vm.Items[0]; // editing 'local'

        string? exportedFile = null;
        vm.AskExportPath = suggested =>
        {
            exportedFile = suggested;
            return Task.FromResult<string?>(null); // cancel write, but path was suggested for target
        };

        vm.ExportCommand.Execute(env2);

        Assert.Equal("staging.postman_environment.json", exportedFile);
    }

    [Fact]
    public void Edit_command_preselects_active_environment_when_parameter_is_null()
    {
        var vm = Vm();
        var editRequested = false;
        vm.EditRequested += () => editRequested = true;
        vm.Editing = null;

        vm.EditCommand.Execute(null);

        Assert.Equal("local", vm.Editing?.Name);
        Assert.True(editRequested);
    }

    [Fact]
    public void Edit_command_preselects_specified_target_environment()
    {
        var vm = Vm();
        var env2 = new EnvironmentSet { Name = "staging" };
        vm.Items.Add(env2);
        var editRequested = false;
        vm.EditRequested += () => editRequested = true;

        vm.EditCommand.Execute(env2);

        Assert.Equal("staging", vm.Editing?.Name);
        Assert.True(editRequested);
    }

    [Fact]
    public void Edit_command_clears_editing_when_target_not_in_items()
    {
        var vm = Vm();
        var stranger = new EnvironmentSet { Name = "alien" };
        vm.Editing = vm.Items[0];
        var editRequested = false;
        vm.EditRequested += () => editRequested = true;

        vm.EditCommand.Execute(stranger);

        Assert.Null(vm.Editing);
        Assert.True(editRequested);
    }

    [Fact]
    public void Edit_command_clears_editing_when_no_active_environment_and_parameter_is_null()
    {
        var vm = new EnvironmentsViewModel(new ObservableCollection<EnvironmentSet> { new() { Name = "env1" } }, null);
        vm.Editing = vm.Items[0];
        var editRequested = false;
        vm.EditRequested += () => editRequested = true;

        vm.EditCommand.Execute(null);

        Assert.Null(vm.Editing);
        Assert.True(editRequested);
    }

    [Fact]
    public void Picker_tooltip_shows_selected_name_then_help_text_and_tracks_changes()
    {
        var vm = Vm();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Equal("local\nActive environment: its variables fill {{name}} placeholders in the requests you send", vm.PickerToolTip);

        vm.Selected!.Name = "production";
        Assert.Equal("production\nActive environment: its variables fill {{name}} placeholders in the requests you send", vm.PickerToolTip);
        Assert.Contains(nameof(EnvironmentsViewModel.PickerToolTip), changed);

        changed.Clear();
        vm.Selected = null;
        Assert.Equal("Active environment: its variables fill {{name}} placeholders in the requests you send", vm.PickerToolTip);
        Assert.Contains(nameof(EnvironmentsViewModel.PickerToolTip), changed);
    }

    [Fact]
    public void Preselects_default_environment_over_active_environment_on_startup()
    {
        var dev = new EnvironmentSet { Id = "dev-id", Name = "dev" };
        var prod = new EnvironmentSet { Id = "prod-id", Name = "prod" };
        var vm = new EnvironmentsViewModel(new ObservableCollection<EnvironmentSet> { dev, prod }, activeId: "dev-id", defaultId: "prod-id");

        Assert.Same(prod, vm.DefaultEnvironment);
        Assert.Same(prod, vm.Selected);
    }

    [Fact]
    public void Falls_back_to_active_environment_when_default_id_is_missing()
    {
        var dev = new EnvironmentSet { Id = "dev-id", Name = "dev" };
        var vm = new EnvironmentsViewModel(new ObservableCollection<EnvironmentSet> { dev }, activeId: "dev-id", defaultId: "deleted-id");

        Assert.Null(vm.DefaultEnvironment);
        Assert.Same(dev, vm.Selected);
    }

    [Fact]
    public void SetDefaultCommand_sets_switches_and_toggles_default_environment()
    {
        var dev = new EnvironmentSet { Id = "dev-id", Name = "dev" };
        var prod = new EnvironmentSet { Id = "prod-id", Name = "prod" };
        var vm = new EnvironmentsViewModel(new ObservableCollection<EnvironmentSet> { dev, prod }, null);
        vm.Editing = dev;

        vm.SetDefaultCommand.Execute(null);
        Assert.Same(dev, vm.DefaultEnvironment);
        Assert.True(vm.IsEditingDefault);

        vm.SetDefaultCommand.Execute(prod);
        Assert.Same(prod, vm.DefaultEnvironment);
        Assert.False(vm.IsEditingDefault);

        vm.SetDefaultCommand.Execute(prod);
        Assert.Null(vm.DefaultEnvironment);
    }

    [Fact]
    public void Removing_default_environment_clears_default()
    {
        var dev = new EnvironmentSet { Id = "dev-id", Name = "dev" };
        var vm = new EnvironmentsViewModel(new ObservableCollection<EnvironmentSet> { dev }, "dev-id", "dev-id");

        vm.DeleteCommand.Execute(dev);

        Assert.Null(vm.DefaultEnvironment);
        Assert.Null(vm.Selected);
    }
}
