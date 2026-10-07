using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class ResponseViewModelTests
{
    static ResponseResult Ok(string body = "{}") => new(200, "OK", 12, body.Length, "H: v", body, null);

    [Fact]
    public void Starts_empty_and_nothing_to_save()
    {
        var vm = new ResponseViewModel();

        Assert.Null(vm.Last);
        Assert.False(vm.HasResponse);
    }

    [Fact]
    public void Show_exposes_the_response_and_clears_the_notice()
    {
        var vm = new ResponseViewModel { Notice = "old" };

        vm.Show(Ok("body"));

        Assert.True(vm.HasResponse);
        Assert.Equal("body", vm.Body);
        Assert.Equal("", vm.Notice);
        Assert.StartsWith("200 OK", vm.Status);
    }

    [Fact]
    public void An_error_result_is_shown_but_cannot_be_saved()
    {
        var vm = new ResponseViewModel();

        vm.Show(new ResponseResult(0, "", 5, 0, "", "", "boom"));

        Assert.False(vm.HasResponse);
        Assert.Contains("boom", vm.Status);
    }

    [Fact]
    public void ShowSaved_labels_the_response_as_saved_and_makes_it_exportable()
    {
        var vm = new ResponseViewModel();

        vm.ShowSaved(Ok("kept").ToSaved(new DateTime(2026, 10, 7, 9, 0, 0, DateTimeKind.Utc)));

        Assert.StartsWith("Saved response (", vm.Status);
        Assert.Contains("200 OK", vm.Status);
        Assert.Equal("kept", vm.Body);
        Assert.True(vm.HasResponse);
    }

    [Fact]
    public void HasResponse_change_is_announced()
    {
        var vm = new ResponseViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Show(Ok());

        Assert.Contains(nameof(ResponseViewModel.HasResponse), raised);
    }
}
