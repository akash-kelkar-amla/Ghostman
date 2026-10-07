using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class HistoryViewModelTests
{
    [Fact]
    public void Add_puts_newest_first_and_caps_the_list()
    {
        var vm = new HistoryViewModel(new ObservableCollection<RequestDef>());

        for (var i = 0; i < HistoryViewModel.MaxItems + 5; i++) vm.Add(new RequestDef { Url = i.ToString() });

        Assert.Equal(HistoryViewModel.MaxItems, vm.Items.Count);
        Assert.Equal((HistoryViewModel.MaxItems + 4).ToString(), vm.Items[0].Url);
    }

    [Fact]
    public void Selecting_an_item_raises_RequestOpened()
    {
        var vm = new HistoryViewModel(new ObservableCollection<RequestDef>());
        var item = new RequestDef { Url = "u" };
        vm.Add(item);
        RequestDef? opened = null;
        vm.RequestOpened += r => opened = r;

        vm.Selected = item;

        Assert.Same(item, opened);
    }
}
