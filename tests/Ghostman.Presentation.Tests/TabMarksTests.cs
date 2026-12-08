using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The dots: a request tab with unsaved changes, and the Params, Headers, Authorization and Body tabs when they hold something.</summary>
public class TabMarksTests
{
    static RequestTabViewModel Tab(RequestDef? request = null) =>
        new((_, _) => Task.CompletedTask, _ => Task.CompletedTask, request, request);

    static List<string?> Raised(System.ComponentModel.INotifyPropertyChanged source)
    {
        var names = new List<string?>();
        source.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }

    [Fact]
    public void Editing_a_row_in_place_marks_the_tab_unsaved_and_says_so()
    {
        var tab = Tab(new RequestDef { Params = [new KeyValue { Key = "a" }] });
        var raised = Raised(tab);

        tab.Editor.Params[0].Value = "1";

        Assert.True(tab.IsDirty);
        Assert.Contains(nameof(RequestTabViewModel.IsDirty), raised);
    }

    [Fact]
    public void Editing_auth_in_place_marks_the_tab_unsaved_and_the_auth_tab_used()
    {
        var tab = Tab();
        var raised = Raised(tab.Editor);

        tab.Editor.Auth.Type = AuthType.Bearer;

        Assert.True(tab.IsDirty);
        Assert.True(tab.Editor.HasAuth);
        Assert.Contains(nameof(RequestEditorViewModel.HasAuth), raised);
    }

    [Fact]
    public void Saving_clears_the_unsaved_mark()
    {
        var tab = Tab();
        tab.Editor.Url = "http://x.test";
        var raised = Raised(tab);

        tab.Origin = tab.Editor.Request;

        Assert.False(tab.IsDirty);
        Assert.Contains(nameof(RequestTabViewModel.IsDirty), raised);
    }

    [Fact]
    public void A_new_request_marks_no_tab()
    {
        var editor = Tab().Editor;

        Assert.False(editor.HasParams);
        Assert.False(editor.HasHeaders);
        Assert.False(editor.HasAuth);   // Inherit, the default, sets nothing of its own
        Assert.False(editor.HasBody);
    }

    [Fact]
    public void Adding_rows_marks_params_and_headers_once_they_have_a_key()
    {
        var editor = Tab().Editor;
        var row = new KeyValue();
        editor.Headers.Add(row);
        Assert.False(editor.HasHeaders);   // the grid's empty new row

        var raised = Raised(editor);
        row.Key = "Accept";
        editor.Params.Add(new KeyValue { Key = "q" });

        Assert.True(editor.HasHeaders);
        Assert.True(editor.HasParams);
        Assert.Contains(nameof(RequestEditorViewModel.HasHeaders), raised);
    }

    [Fact]
    public void Path_variables_mark_params()
    {
        var editor = Tab().Editor;

        editor.Url = "http://x.test/users/:id";

        Assert.True(editor.HasParams);
    }

    [Theory]
    [InlineData(BodyType.Raw, true)]
    [InlineData(BodyType.UrlEncoded, false)]
    public void Body_mark_follows_the_selected_body_type(BodyType type, bool expected)
    {
        var editor = Tab().Editor;
        editor.Body = "{}";

        editor.BodyType = type;

        Assert.Equal(expected, editor.HasBody);
    }

    [Fact]
    public void Loading_another_request_watches_its_rows()
    {
        var editor = Tab().Editor;
        editor.Load(new RequestDef { Headers = [new KeyValue()] });
        var raised = Raised(editor);

        editor.Headers[0].Key = "X";

        Assert.True(editor.HasHeaders);
        Assert.Contains(nameof(RequestEditorViewModel.HasHeaders), raised);
    }

    [Fact]
    public void Cloned_auth_does_not_carry_listeners()
    {
        var auth = new AuthDef();
        var calls = 0;
        auth.PropertyChanged += (_, _) => calls++;

        auth.Clone().Token = "t";

        Assert.Equal(0, calls);
    }
}
