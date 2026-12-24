using System.ComponentModel;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class BulkEditTests
{
    static List<string?> TrackPropertyChanges(INotifyPropertyChanged source)
    {
        var properties = new List<string?>();
        source.PropertyChanged += (_, e) => properties.Add(e.PropertyName);
        return properties;
    }

    [Fact]
    public void ToText_empty_collection_returns_empty_string()
    {
        Assert.Equal("", BulkEdit.ToText([]));
        Assert.Equal("", BulkEdit.ToText(null!));
    }

    [Fact]
    public void ToText_single_row_formats_key_value()
    {
        var rows = new List<KeyValue>
        {
            new() { Key = "Authorization", Value = "Bearer token" }
        };

        var text = BulkEdit.ToText(rows);

        Assert.Equal("Authorization:Bearer token", text);
    }

    [Fact]
    public void ToText_single_row_with_empty_value_formats_with_trailing_colon()
    {
        var rows = new List<KeyValue>
        {
            new() { Key = "debug", Value = "" }
        };

        var text = BulkEdit.ToText(rows);

        Assert.Equal("debug:", text);
    }

    [Fact]
    public void ToText_multiple_rows_joined_with_newlines()
    {
        var rows = new List<KeyValue>
        {
            new() { Key = "foo", Value = "bar" },
            new() { Key = "baz", Value = "qux" }
        };

        var text = BulkEdit.ToText(rows);

        Assert.Equal("foo:bar\nbaz:qux", text);
    }

    [Fact]
    public void ToText_disabled_rows_prefixed_with_double_slash()
    {
        var rows = new List<KeyValue>
        {
            new() { Key = "active", Value = "true", Enabled = true },
            new() { Key = "inactive", Value = "false", Enabled = false },
            new() { Key = "emptyValDisabled", Value = "", Enabled = false }
        };

        var text = BulkEdit.ToText(rows);

        Assert.Equal("active:true\n//inactive:false\n//emptyValDisabled:", text);
    }

    [Fact]
    public void ToText_skips_empty_and_whitespace_rows()
    {
        var rows = new List<KeyValue>
        {
            new() { Key = "", Value = "" },
            new() { Key = "   ", Value = " \t " },
            new() { Key = "keep", Value = "this" },
            new() { Key = "", Value = "" }
        };

        var text = BulkEdit.ToText(rows);

        Assert.Equal("keep:this", text);
    }

    /// <summary>Rows are written as key=value, with // before a disabled one.</summary>
    [Theory]
    [InlineData("key1:val1\nkey2:val2", "key1=val1|key2=val2")]
    [InlineData("//key1:val1\n// key2:val2\n//  key3:val3", "//key1=val1|//key2=val2|//key3=val3")]
    [InlineData("foo:bar:baz", "foo=bar:baz")]                              // only the first colon splits
    [InlineData("solo\n// soloDisabled", "solo=|//soloDisabled=")]          // no colon: a key without a value
    [InlineData("k: v\nk2:  twoSpaces", "k=v|k2= twoSpaces")]               // one space after the colon is dropped
    [InlineData("\n  \n\t\nfoo:bar\n\n  //  \n\n", "foo=bar")]              // blank lines are ignored
    public void Parse_reads_rows(string text, string expected) =>
        Assert.Equal(expected, string.Join("|", BulkEdit.Parse(text).Select(r => $"{(r.Enabled ? "" : "//")}{r.Key}={r.Value}")));

    [Fact]
    public void Parse_preserves_description_from_existing_rows()
    {
        var existing = new List<KeyValue>
        {
            new() { Key = "foo", Value = "old", Description = "Existing Description" },
            new() { Key = "bar", Value = "old", Description = "Bar Description" }
        };

        var text = "foo: new\nbar: new\nbaz: new";

        var parsed = BulkEdit.Parse(text, existing);

        Assert.Equal(3, parsed.Count);
        Assert.Equal("Existing Description", parsed[0].Description);
        Assert.Equal("Bar Description", parsed[1].Description);
        Assert.Equal("", parsed[2].Description);
    }

    [Fact]
    public void Parse_null_or_empty_returns_empty_list()
    {
        Assert.Empty(BulkEdit.Parse(null));
        Assert.Empty(BulkEdit.Parse(""));
        Assert.Empty(BulkEdit.Parse("   \t   \n  "));
    }

    [Fact]
    public void RoundTrip_ToText_followed_by_Parse_produces_equal_rows()
    {
        var original = new List<KeyValue>
        {
            new() { Key = "k1", Value = "v1", Enabled = true, Description = "desc1" },
            new() { Key = "k2", Value = "v2", Enabled = false, Description = "desc2" },
            new() { Key = "k3", Value = "", Enabled = true, Description = "desc3" }
        };

        var text = BulkEdit.ToText(original);
        var parsed = BulkEdit.Parse(text, original);

        Assert.Equal(original.Count, parsed.Count);
        for (int i = 0; i < original.Count; i++)
        {
            Assert.Equal(original[i].Key, parsed[i].Key);
            Assert.Equal(original[i].Value, parsed[i].Value);
            Assert.Equal(original[i].Enabled, parsed[i].Enabled);
            Assert.Equal(original[i].Description, parsed[i].Description);
        }
    }

    [Fact]
    public void RequestEditor_default_state()
    {
        var editor = new RequestEditorViewModel();

        Assert.False(editor.IsParamsBulkEdit);
        Assert.Equal("Bulk Edit", editor.ParamsBulkButtonText);
        Assert.False(editor.IsHeadersBulkEdit);
        Assert.Equal("Bulk Edit", editor.HeadersBulkButtonText);
    }

    [Fact]
    public void RequestEditor_toggle_params_bulk_edit_updates_state_and_populates_text()
    {
        var editor = new RequestEditorViewModel();
        editor.Params.Add(new KeyValue { Key = "page", Value = "1" });
        editor.Params.Add(new KeyValue { Key = "limit", Value = "50", Enabled = false });

        var raised = TrackPropertyChanges(editor);

        editor.ToggleParamsBulkEditCommand.Execute(null);

        Assert.True(editor.IsParamsBulkEdit);
        Assert.Equal("Key-Value Edit", editor.ParamsBulkButtonText);
        Assert.Equal("page:1\n//limit:50", editor.ParamsBulkText);
        Assert.Contains(nameof(RequestEditorViewModel.IsParamsBulkEdit), raised);
        Assert.Contains(nameof(RequestEditorViewModel.ParamsBulkButtonText), raised);
        Assert.Contains(nameof(RequestEditorViewModel.ParamsBulkText), raised);
    }

    [Fact]
    public void RequestEditor_toggle_headers_bulk_edit_updates_state_and_populates_text()
    {
        var editor = new RequestEditorViewModel();
        editor.Headers.Add(new KeyValue { Key = "Accept", Value = "application/json" });

        var raised = TrackPropertyChanges(editor);

        editor.ToggleHeadersBulkEditCommand.Execute(null);

        Assert.True(editor.IsHeadersBulkEdit);
        Assert.Equal("Key-Value Edit", editor.HeadersBulkButtonText);
        Assert.Equal("Accept:application/json", editor.HeadersBulkText);
        Assert.Contains(nameof(RequestEditorViewModel.IsHeadersBulkEdit), raised);
        Assert.Contains(nameof(RequestEditorViewModel.HeadersBulkButtonText), raised);
        Assert.Contains(nameof(RequestEditorViewModel.HeadersBulkText), raised);
    }

    [Fact]
    public void RequestEditor_editing_ParamsBulkText_updates_Params_and_HasParams()
    {
        var editor = new RequestEditorViewModel();
        Assert.False(editor.HasParams);

        editor.ToggleParamsBulkEditCommand.Execute(null);
        var raised = TrackPropertyChanges(editor);

        editor.ParamsBulkText = "filter:active\nsort:asc";

        Assert.True(editor.HasParams);
        Assert.Equal(2, editor.Params.Count);
        Assert.Equal("filter", editor.Params[0].Key);
        Assert.Equal("active", editor.Params[0].Value);
        Assert.Equal("sort", editor.Params[1].Key);
        Assert.Equal("asc", editor.Params[1].Value);
        Assert.Contains(nameof(RequestEditorViewModel.HasParams), raised);

        editor.ParamsBulkText = "";
        Assert.False(editor.HasParams);
        Assert.Empty(editor.Params);
    }

    [Fact]
    public void RequestEditor_editing_HeadersBulkText_updates_Headers_and_HasHeaders()
    {
        var editor = new RequestEditorViewModel();
        Assert.False(editor.HasHeaders);

        editor.ToggleHeadersBulkEditCommand.Execute(null);
        var raised = TrackPropertyChanges(editor);

        editor.HeadersBulkText = "Content-Type: application/json";

        Assert.True(editor.HasHeaders);
        Assert.Single(editor.Headers);
        Assert.Equal("Content-Type", editor.Headers[0].Key);
        Assert.Equal("application/json", editor.Headers[0].Value);
        Assert.Contains(nameof(RequestEditorViewModel.HasHeaders), raised);

        editor.HeadersBulkText = "";
        Assert.False(editor.HasHeaders);
        Assert.Empty(editor.Headers);
    }

    [Fact]
    public void RequestEditor_loading_another_request_while_bulk_edit_active_updates_bulk_text()
    {
        var editor = new RequestEditorViewModel();
        editor.ToggleParamsBulkEditCommand.Execute(null);
        editor.ToggleHeadersBulkEditCommand.Execute(null);

        var request = new RequestDef
        {
            Params = [new KeyValue { Key = "q", Value = "ghostman" }],
            Headers = [new KeyValue { Key = "User-Agent", Value = "Ghostman/1.0" }]
        };

        editor.Load(request);

        Assert.True(editor.IsParamsBulkEdit);
        Assert.True(editor.IsHeadersBulkEdit);
        Assert.Equal("q:ghostman", editor.ParamsBulkText);
        Assert.Equal("User-Agent:Ghostman/1.0", editor.HeadersBulkText);
    }

    [Fact]
    public void RequestEditor_importing_curl_while_bulk_edit_active_updates_bulk_text()
    {
        var editor = new RequestEditorViewModel();
        editor.Params.Add(new KeyValue { Key = "old", Value = "param" });
        editor.ToggleParamsBulkEditCommand.Execute(null);
        editor.ToggleHeadersBulkEditCommand.Execute(null);

        var curl = "curl \"http://example.com/api\" -H \"X-Custom: 123\"";
        var imported = editor.ImportCurl(curl);

        Assert.True(imported);
        Assert.True(editor.IsParamsBulkEdit);
        Assert.True(editor.IsHeadersBulkEdit);
        Assert.Equal("", editor.ParamsBulkText);
        Assert.Equal("X-Custom:123", editor.HeadersBulkText);
    }

    [Fact]
    public void RequestEditor_toggling_back_to_key_value_edit_keeps_updated_rows()
    {
        var editor = new RequestEditorViewModel();
        editor.Params.Add(new KeyValue { Key = "oldParam", Value = "oldVal", Description = "Param Note" });
        editor.Headers.Add(new KeyValue { Key = "oldHeader", Value = "oldVal", Description = "Header Note" });

        // Toggle to bulk edit
        editor.ToggleParamsBulkEditCommand.Execute(null);
        editor.ToggleHeadersBulkEditCommand.Execute(null);

        // Edit bulk text
        editor.ParamsBulkText = "oldParam: newVal\n//newParam:added";
        editor.HeadersBulkText = "oldHeader: newVal\nnewHeader:added";

        // Toggle back to Key-Value Edit
        editor.ToggleParamsBulkEditCommand.Execute(null);
        editor.ToggleHeadersBulkEditCommand.Execute(null);

        Assert.False(editor.IsParamsBulkEdit);
        Assert.Equal("Bulk Edit", editor.ParamsBulkButtonText);
        Assert.Equal(2, editor.Params.Count);
        Assert.Equal("oldParam", editor.Params[0].Key);
        Assert.Equal("newVal", editor.Params[0].Value);
        Assert.True(editor.Params[0].Enabled);
        Assert.Equal("Param Note", editor.Params[0].Description);
        Assert.Equal("newParam", editor.Params[1].Key);
        Assert.Equal("added", editor.Params[1].Value);
        Assert.False(editor.Params[1].Enabled);

        Assert.False(editor.IsHeadersBulkEdit);
        Assert.Equal("Bulk Edit", editor.HeadersBulkButtonText);
        Assert.Equal(2, editor.Headers.Count);
        Assert.Equal("oldHeader", editor.Headers[0].Key);
        Assert.Equal("newVal", editor.Headers[0].Value);
        Assert.True(editor.Headers[0].Enabled);
        Assert.Equal("Header Note", editor.Headers[0].Description);
        Assert.Equal("newHeader", editor.Headers[1].Key);
        Assert.Equal("added", editor.Headers[1].Value);
        Assert.True(editor.Headers[1].Enabled);
    }
}
