using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Presentation.Tests;

public class QueryParamsSyncTests
{
    [Fact]
    public void Editing_url_updates_params_grid_and_has_params()
    {
        var editor = new RequestEditorViewModel();

        editor.Url = "https://api.example.com/users?a=1&b=two#frag";

        Assert.True(editor.HasParams);
        Assert.Equal(2, editor.Params.Count);
        Assert.Equal(("a", "1"), (editor.Params[0].Key, editor.Params[0].Value));
        Assert.Equal(("b", "two"), (editor.Params[1].Key, editor.Params[1].Value));

        editor.Url = "https://api.example.com/users#frag";

        Assert.False(editor.HasParams);
        Assert.Empty(editor.Params);
    }

    [Fact]
    public void Editing_params_updates_url_and_preserves_fragment_and_path_variables()
    {
        var editor = new RequestEditorViewModel();
        editor.Url = "https://api.example.com/users/:id#details";

        editor.Params.Add(new KeyValue("a", "1"));
        Assert.Equal("https://api.example.com/users/:id?a=1#details", editor.Url);

        editor.Params[0].Value = "42";
        Assert.Equal("https://api.example.com/users/:id?a=42#details", editor.Url);

        editor.Params[0].Key = "page";
        Assert.Equal("https://api.example.com/users/:id?page=42#details", editor.Url);

        editor.Params.RemoveAt(0);
        Assert.Equal("https://api.example.com/users/:id#details", editor.Url);
        Assert.Single(editor.PathVariables);
        Assert.Equal("id", editor.PathVariables[0].Key);
    }

    [Fact]
    public void Disabling_and_reenabling_param_updates_url_without_losing_row()
    {
        var editor = new RequestEditorViewModel();
        editor.Url = "https://api.example.com/items?a=1&b=2";

        editor.Params[0].Enabled = false;
        Assert.Equal("https://api.example.com/items?b=2", editor.Url);
        Assert.Equal(2, editor.Params.Count);

        editor.Params[0].Enabled = true;
        Assert.Equal("https://api.example.com/items?a=1&b=2", editor.Url);
    }

    [Fact]
    public void Adding_blank_param_row_does_not_strip_trailing_question_mark()
    {
        var editor = new RequestEditorViewModel();
        editor.Url = "https://api.example.com/items?";

        editor.Params.Add(new KeyValue());

        Assert.Equal("https://api.example.com/items?", editor.Url);
    }

    [Fact]
    public void Bulk_edit_and_url_stay_in_sync()
    {
        var editor = new RequestEditorViewModel();
        editor.Url = "https://api.example.com/items?a=1";
        editor.ToggleParamsBulkEditCommand.Execute(null);

        Assert.Equal("a:1", editor.ParamsBulkText);

        editor.ParamsBulkText = "a:1\nb:2\n//off:3";
        Assert.Equal("https://api.example.com/items?a=1&b=2", editor.Url);

        editor.Url = "https://api.example.com/items?x=9";
        Assert.Equal("x:9\n//off:3", editor.ParamsBulkText);
    }

    [Fact]
    public void ImportCurl_populates_params_from_url_query()
    {
        var editor = new RequestEditorViewModel();

        var imported = editor.ImportCurl("curl \"https://api.example.com/search?q=hello&page=2\"");

        Assert.True(imported);
        Assert.Equal(2, editor.Params.Count);
        Assert.Equal(("q", "hello"), (editor.Params[0].Key, editor.Params[0].Value));
        Assert.Equal(("page", "2"), (editor.Params[1].Key, editor.Params[1].Value));
    }

    [Fact]
    public void Opening_postman_imported_request_reconciles_url_without_marking_dirty()
    {
        var stored = new RequestDef
        {
            Name = "List",
            Url = "https://api.example.com/items",
            Params = [new KeyValue("page", "2"), new KeyValue("off", "1", enabled: false)]
        };

        var tab = new RequestTabViewModel((_, _) => Task.CompletedTask, _ => Task.CompletedTask, stored, stored);

        Assert.Equal("https://api.example.com/items?page=2", tab.Editor.Url);
        Assert.False(tab.IsDirty);

        tab.Editor.Params[0].Value = "3";
        Assert.Equal("https://api.example.com/items?page=3", tab.Editor.Url);
        Assert.True(tab.IsDirty);
    }
}
