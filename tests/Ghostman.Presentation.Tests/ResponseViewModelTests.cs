using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class ResponseViewModelTests
{
    static ResponseResult Ok(string body = "{}") => new(200, "OK", 12, body.Length, "H: v", body, null);

    static SavedResponse Saved(string name, string body = "kept") =>
        new() { Name = name, Status = 200, Reason = "OK", Body = body, SavedAt = new DateTime(2026, 10, 7, 9, 0, 0, DateTimeKind.Utc) };

    [Fact]
    public void Starts_empty_and_nothing_to_save()
    {
        var vm = new ResponseViewModel();

        Assert.Null(vm.Last);
        Assert.False(vm.HasResponse);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public void Show_exposes_the_response_and_clears_the_notice()
    {
        var vm = new ResponseViewModel { Notice = "old" };

        vm.Show(Ok("body"));

        Assert.True(vm.HasResponse);
        Assert.True(vm.CanSave);
        Assert.Equal("body", vm.Body);
        Assert.Equal("", vm.Notice);
        Assert.StartsWith("200 OK", vm.Status);
    }

    [Fact]   // #54
    public void Status_line_names_the_final_url_after_a_redirect()
    {
        var vm = new ResponseViewModel();

        vm.Show(Ok() with { RedirectedTo = "http://x.test/final" });
        Assert.EndsWith("   from http://x.test/final", vm.Status);

        vm.Show(Ok());
        Assert.DoesNotContain("from", vm.Status);
    }

    [Fact]
    public void An_error_result_is_shown_but_cannot_be_saved()
    {
        var vm = new ResponseViewModel();

        vm.Show(new ResponseResult(0, "", 5, 0, "", "", "boom"));

        Assert.False(vm.HasResponse);
        Assert.False(vm.CanSave);
        Assert.Contains("boom", vm.Status);
    }

    [Fact]
    public void Choosing_a_saved_response_shows_it_by_name_and_it_cannot_be_saved_again()
    {
        var vm = new ResponseViewModel();
        vm.Show(Ok("live"));
        var saved = Saved("login ok");

        vm.SelectedSaved = saved;

        Assert.Same(saved, vm.SelectedSaved);
        Assert.DoesNotContain("Saved", vm.Status);   // the tree says which example it is; the bar shows only the status
        Assert.Equal("kept", vm.Body);
        Assert.True(vm.HasResponse);     // exportable
        Assert.False(vm.CanSave);        // already stored
    }

    [Fact]
    public void A_new_live_response_clears_the_saved_selection()
    {
        var vm = new ResponseViewModel { SelectedSaved = Saved("a") };

        vm.Show(Ok("live"));

        Assert.Null(vm.SelectedSaved);
        Assert.True(vm.CanSave);
    }

    [Fact]
    public void Clearing_the_selection_from_the_view_is_ignored()
    {
        var saved = Saved("a");
        var vm = new ResponseViewModel { SelectedSaved = saved };

        vm.SelectedSaved = null;

        Assert.Same(saved, vm.SelectedSaved);
    }

    [Fact]
    public void Clear_returns_to_the_initial_state()
    {
        var vm = new ResponseViewModel { SelectedSaved = Saved("a"), Notice = "n" };

        vm.Clear();

        Assert.Null(vm.SelectedSaved);
        Assert.Null(vm.Last);
        Assert.Equal("No response yet", vm.Status);
        Assert.Equal("", vm.Body);
        Assert.Equal("", vm.Notice);
    }

    [Fact]
    public void HasResponse_and_CanSave_changes_are_announced()
    {
        var vm = new ResponseViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Show(Ok());

        Assert.Contains(nameof(ResponseViewModel.HasResponse), raised);
        Assert.Contains(nameof(ResponseViewModel.CanSave), raised);
    }

    [Fact]
    public void Failure_status_has_no_timing_and_its_tooltip_holds_the_whole_text_and_the_detail()   // #59
    {
        var vm = new ResponseViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        var error = "Could not make a secure (HTTPS) connection: " + new string('x', 300);

        vm.Show(new ResponseResult(0, "", 40, 0, "", "", error, ErrorDetail: "The SSL connection could not be established -> Cannot determine the frame size"));

        Assert.Equal($"Error: {error}", vm.Status);
        Assert.Equal($"Error: {error}\n\nThe SSL connection could not be established -> Cannot determine the frame size", vm.StatusToolTip);
        Assert.Contains(nameof(ResponseViewModel.StatusToolTip), raised);

        vm.Show(Ok());
        Assert.Equal(vm.Status, vm.StatusToolTip);
    }
}
