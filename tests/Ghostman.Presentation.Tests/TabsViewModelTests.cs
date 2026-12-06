using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class TabsViewModelTests
{
    static TabsViewModel Vm(Func<RequestTabViewModel, Task>? send = null) => new((t, _) => send?.Invoke(t) ?? Task.CompletedTask);

    [Fact]
    public void Starts_with_one_blank_tab_selected()
    {
        var vm = Vm();

        Assert.Single(vm.Items);
        Assert.Same(vm.Items[0], vm.Selected);
        Assert.Equal("GET New request", vm.Selected.Title);
    }

    [Fact]
    public void New_command_adds_and_selects_a_tab()
    {
        var vm = Vm();

        vm.NewCommand.Execute(null);

        Assert.Equal(2, vm.Items.Count);
        Assert.Same(vm.Items[1], vm.Selected);
    }

    [Fact]
    public void Select_command_switches_to_the_given_tab()
    {
        var vm = Vm();
        vm.NewCommand.Execute(null);

        vm.SelectCommand.Execute(vm.Items[0]);

        Assert.Same(vm.Items[0], vm.Selected);
    }

    [Fact]
    public void Opening_a_request_loads_a_copy_not_the_original()
    {
        var vm = Vm();
        var saved = new RequestDef { Name = "a", Url = "u" };

        var tab = vm.Open(saved, saved);
        tab.Editor.Url = "changed";

        Assert.Equal("u", saved.Url);
    }

    [Fact]
    public void Opening_an_already_open_saved_request_selects_its_tab()
    {
        var vm = Vm();
        var saved = new RequestDef { Name = "a" };
        var first = vm.Open(saved, saved);
        vm.NewCommand.Execute(null);

        var again = vm.Open(saved, saved);

        Assert.Same(first, again);
        Assert.Same(first, vm.Selected);
        Assert.Equal(3, vm.Items.Count);
    }

    [Fact]
    public void History_style_open_without_origin_always_makes_a_new_tab()
    {
        var vm = Vm();
        var r = new RequestDef { Url = "u" };

        vm.Open(r);
        vm.Open(r);

        Assert.Equal(3, vm.Items.Count);
    }

    [Fact]
    public void Closing_the_selected_tab_selects_its_neighbour()
    {
        var vm = Vm();
        vm.NewCommand.Execute(null);
        vm.NewCommand.Execute(null);
        var middle = vm.Items[1];
        vm.Selected = middle;

        middle.CloseCommand.Execute(null);

        Assert.Equal(2, vm.Items.Count);
        Assert.Same(vm.Items[1], vm.Selected);
    }

    [Fact]
    public void Closing_the_last_tab_leaves_a_blank_one()
    {
        var vm = Vm();
        var only = vm.Items[0];

        only.CloseCommand.Execute(null);

        Assert.Single(vm.Items);
        Assert.NotSame(only, vm.Items[0]);
        Assert.Same(vm.Items[0], vm.Selected);
    }

    [Fact]
    public void Clearing_the_selection_is_ignored()
    {
        var vm = Vm();

        vm.Selected = null!;

        Assert.NotNull(vm.Selected);
    }

    [Fact]
    public void Tab_title_follows_method_and_name_then_url_and_truncates()
    {
        var tab = Vm().Selected;

        tab.Editor.Url = "http://x.test";
        Assert.Equal("GET http://x.test", tab.Title);

        tab.Editor.Name = "login";
        Assert.Equal("GET login", tab.Title);

        tab.Editor.Name = new string('n', 60);
        Assert.Equal(28, tab.Title.Length);
        Assert.EndsWith("…", tab.Title);
        Assert.Equal("GET " + new string('n', 60), tab.FullTitle);   // what hovering the tab shows
        Assert.Equal("GET", tab.Badge);   // the title in two parts, so the view can colour the method
        Assert.Equal(tab.Title, tab.Badge + " " + tab.Label);
        Assert.Equal(tab.FullTitle, tab.ToString());   // what UI Automation falls back to, not the type name (#46)
    }

    [Fact]
    public async Task Send_runs_for_the_tab_that_owns_the_command()
    {
        RequestTabViewModel? sent = null;
        var vm = Vm(t => { sent = t; return Task.CompletedTask; });
        var first = vm.Selected;
        vm.NewCommand.Execute(null);

        first.SendCommand.Execute(null);
        await Task.Yield();

        Assert.Same(first, sent);
    }

    [Fact]
    public void A_slow_send_in_one_tab_does_not_block_another_tab()
    {
        var gate = new TaskCompletionSource();
        var vm = Vm(_ => gate.Task);
        var a = vm.Selected;
        vm.NewCommand.Execute(null);
        var b = vm.Selected;

        a.SendCommand.Execute(null);

        Assert.False(a.SendCommand.CanExecute(null));
        Assert.True(b.SendCommand.CanExecute(null));
        gate.SetResult();
    }

    [Fact]
    public void Duplicate_opens_an_unsaved_copy_of_the_tab_in_a_new_tab()
    {
        var vm = Vm();
        var saved = new RequestDef { Name = "a", Url = "u" };
        var tab = vm.Open(saved, saved);
        tab.Editor.Url = "edited";

        vm.DuplicateCommand.Execute(tab);

        Assert.Equal(3, vm.Items.Count);
        Assert.Same(vm.Items[2], vm.Selected);
        Assert.Equal("edited", vm.Selected.Editor.Url);
        Assert.Null(vm.Selected.Origin);
        vm.Selected.Editor.Url = "copy";
        Assert.Equal("edited", tab.Editor.Url);
    }

    static TabsViewModel DirtyTabs(out RequestTabViewModel clean, out RequestTabViewModel dirty, List<RequestTabViewModel> asked)
    {
        var vm = Vm();
        clean = vm.Items[0];
        dirty = vm.Open();
        dirty.Editor.Url = "edited";
        vm.ConfirmClose = t => { asked.Add(t); return Task.FromResult(false); };   // the user keeps every dirty tab
        return vm;
    }

    [Fact]
    public void Close_others_closes_every_other_tab_and_still_asks_about_unsaved_edits()
    {
        var asked = new List<RequestTabViewModel>();
        var vm = DirtyTabs(out var clean, out var dirty, asked);
        var third = vm.Open();

        vm.CloseOthersCommand.Execute(third);

        Assert.Equal(new[] { dirty, third }, vm.Items);
        Assert.Equal(new[] { dirty }, asked);
    }

    [Fact]
    public void Force_close_discards_unsaved_edits_without_asking()
    {
        var asked = new List<RequestTabViewModel>();
        var vm = DirtyTabs(out var clean, out var dirty, asked);

        vm.ForceCloseCommand.Execute(dirty);

        Assert.Equal(new[] { clean }, vm.Items);
        Assert.Empty(asked);
    }

    [Fact]
    public void Close_all_keeps_the_tabs_the_user_keeps()
    {
        var asked = new List<RequestTabViewModel>();
        var vm = DirtyTabs(out _, out var dirty, asked);

        vm.CloseAllCommand.Execute(null);

        Assert.Equal(new[] { dirty }, vm.Items);
        Assert.Same(dirty, vm.Selected);
    }

    [Fact]
    public void Force_close_all_leaves_one_fresh_tab()
    {
        var asked = new List<RequestTabViewModel>();
        var vm = DirtyTabs(out var clean, out var dirty, asked);

        vm.ForceCloseAllCommand.Execute(null);

        var only = Assert.Single(vm.Items);
        Assert.NotSame(clean, only);
        Assert.NotSame(dirty, only);
        Assert.Same(only, vm.Selected);
        Assert.Empty(asked);
    }
}
