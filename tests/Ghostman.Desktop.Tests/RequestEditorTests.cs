using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;
using Xunit;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// Tests for Phase 5.3 Step 3.1: Request Editor in Avalonia (charter areas 1–4, 15; RQ-5.3.1.1–RQ-5.3.1.8).
/// </summary>
public class RequestEditorTests
{
    static (MainWindow Window, MainViewModel Vm) Shown()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    static void Click(Button button)
    {
        if (button.Command is { } command) command.Execute(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    static T Find<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    [AvaloniaFact]
    public void Params_grid_renders_rows_checkbox_add_and_remove()
    {
        var (window, vm) = Shown();
        var tabs = window.FindControl<TabControl>("RequestTabs")!;
        tabs.SelectedIndex = 0; // Params
        Dispatcher.UIThread.RunJobs();

        var paramsGrid = window.FindControl<KeyValueGrid>("ParamsGrid")!;
        var paramsDot = window.FindControl<Ellipse>("ParamsDot")!;

        Assert.False(paramsDot.IsVisible);

        // Add a param via VM
        vm.Editor.Params.Add(new KeyValue { Key = "page", Value = "1", Enabled = true, Description = "Page number" });
        Dispatcher.UIThread.RunJobs();

        Assert.True(paramsDot.IsVisible);

        // Click "+ Add" button in KeyValueGrid
        var addBtn = paramsGrid.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "+ Add param");
        Click(addBtn);

        Assert.Equal(2, vm.Editor.Params.Count);
        Assert.True(vm.Editor.Params[1].Enabled);

        // Find and click delete on the second row
        var delButtons = paramsGrid.GetVisualDescendants().OfType<Button>().Where(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Delete row").ToArray();
        Assert.Equal(2, delButtons.Length);
        Click(delButtons[1]);

        Assert.Single(vm.Editor.Params);
        Assert.Equal("page", vm.Editor.Params[0].Key);

        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(KeyValueGridKind.Standard, "Key|Value|Description", 1)]
    [InlineData(KeyValueGridKind.Headers, "Key|Value|Description", 1)]
    [InlineData(KeyValueGridKind.PathVariables, "Key|Value|Description", 0)]
    [InlineData(KeyValueGridKind.FormData, "Key|File|Value / file path|Description", 2)]
    [InlineData(KeyValueGridKind.Files, "Variable|File path|Description", 1)]
    public void Grid_kind_lines_up_titles_with_cells_that_edit_the_row(KeyValueGridKind kind, string titles, int checks)
    {
        TestShell.NewWindow(out _); // app resources
        var row = new FormField { Key = "k", Value = "v", Description = "d" };
        var grid = new KeyValueGrid { Kind = kind, ItemsSource = new ObservableCollection<FormField> { row } };
        var window = new Window { Width = 800, Height = 200, Content = grid };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        T[] Visible<T>() where T : Control => grid.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible).ToArray();
        double Left(Control c) => c.TranslatePoint(default, grid)!.Value.X;

        var header = Visible<TextBlock>().Where(t => titles.Split('|').Contains(t.Text) && t.FontSize == 12).ToArray();
        Assert.Equal(titles.Split('|'), header.Select(t => t.Text));
        var boxes = Visible<TextBox>();
        Assert.Equal(Left(header[^1]) - 8, Left(boxes[^1]) - 2, 1.0); // description title over its box
        Assert.Equal(Left(header[^2]) - 8, Left(boxes[^2]) - 2, 1.0); // value

        boxes[^1].Text = "new description";
        boxes[^2].Text = "new value";
        Assert.Equal(("new value", "new description"), (row.Value, row.Description));
        var ticks = Visible<CheckBox>();
        Assert.Equal(checks, ticks.Length);
        foreach (var tick in ticks) tick.IsChecked = !tick.IsChecked;
        Assert.Equal((checks == 0, checks == 2), (row.Enabled, row.IsFile));
        window.Close();
    }

    [AvaloniaFact]
    public void Path_variables_grid_shows_when_url_has_colon_params()
    {
        var (window, vm) = Shown();
        var tabs = window.FindControl<TabControl>("RequestTabs")!;
        tabs.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();

        var pathSection = window.FindControl<StackPanel>("PathParamsSection")!;
        var pathGrid = window.FindControl<KeyValueGrid>("PathParamsGrid")!;

        Assert.False(pathSection.IsVisible);

        // URL with :userId and :postId
        vm.Editor.Url = "https://api.example.com/users/:userId/posts/:postId";
        Dispatcher.UIThread.RunJobs();

        Assert.True(pathSection.IsVisible);
        Assert.Equal(2, vm.Editor.PathVariables.Count);
        Assert.Equal("userId", vm.Editor.PathVariables[0].Key);
        Assert.Equal("postId", vm.Editor.PathVariables[1].Key);

        // Setting value in PathVariables updates the VM
        vm.Editor.PathVariables[0].Value = "42";
        Assert.Equal("42", vm.Editor.PathVariables[0].Value);

        window.Close();
    }

    [AvaloniaFact]
    public void Headers_grid_renders_rows_with_offers_header_names()
    {
        var (window, vm) = Shown();
        var tabs = window.FindControl<TabControl>("RequestTabs")!;
        tabs.SelectedIndex = 1; // Headers
        Dispatcher.UIThread.RunJobs();

        var headersGrid = window.FindControl<KeyValueGrid>("HeadersGrid")!;
        var headersDot = window.FindControl<Ellipse>("HeadersDot")!;

        Assert.False(headersDot.IsVisible);

        vm.Editor.Headers.Add(new KeyValue { Key = "Accept", Value = "application/json", Enabled = true });
        Dispatcher.UIThread.RunJobs();

        Assert.True(headersDot.IsVisible);

        var keyBox = headersGrid.GetVisualDescendants().OfType<VariableTextBox>().First();
        Assert.True(keyBox.OffersHeaderNames);

        window.Close();
    }

    [AvaloniaFact]
    public void Bulk_edit_round_trips_for_params_and_headers()
    {
        var (window, vm) = Shown();
        var tabs = window.FindControl<TabControl>("RequestTabs")!;
        tabs.SelectedIndex = 0; // Params
        Dispatcher.UIThread.RunJobs();

        var paramsGrid = window.FindControl<KeyValueGrid>("ParamsGrid")!;
        var bulkBox = window.FindControl<TextBox>("ParamsBulkTextBox")!;
        var bulkBtn = window.FindControl<Button>("ParamsBulkEditButton")!;

        Assert.True(paramsGrid.IsVisible);
        Assert.False(bulkBox.IsVisible);

        // Toggle to bulk edit
        Click(bulkBtn);

        Assert.False(paramsGrid.IsVisible);
        Assert.True(bulkBox.IsVisible);

        // Enter multi-line plain text with commented line
        bulkBox.Text = "foo:bar\n//disabledKey:val\nbaz:qux";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(3, vm.Editor.Params.Count);
        Assert.Equal("foo", vm.Editor.Params[0].Key);
        Assert.True(vm.Editor.Params[0].Enabled);
        Assert.Equal("disabledKey", vm.Editor.Params[1].Key);
        Assert.False(vm.Editor.Params[1].Enabled);
        Assert.Equal("baz", vm.Editor.Params[2].Key);
        Assert.True(vm.Editor.Params[2].Enabled);

        // Toggle back to Key-Value grid
        Click(bulkBtn);

        Assert.True(paramsGrid.IsVisible);
        Assert.False(bulkBox.IsVisible);

        window.Close();
    }

    [AvaloniaFact]
    public void Authorization_tab_shows_only_chosen_type_and_preserves_values_when_switched()
    {
        var (window, vm) = Shown();
        var tabs = window.FindControl<TabControl>("RequestTabs")!;
        tabs.SelectedIndex = 2; // Authorization
        Dispatcher.UIThread.RunJobs();

        var authEditor = window.FindControl<AuthEditor>("RequestAuth")!;
        var authDot = window.FindControl<Ellipse>("AuthDot")!;
        var typePicker = authEditor.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "AuthTypePicker");

        // Default is Inherit for a new request
        Assert.False(authDot.IsVisible);
        var inheritPanel = authEditor.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == "InheritPanel");
        Assert.True(inheritPanel.IsVisible);

        // Switch to None
        typePicker.SelectedItem = AuthType.None;
        Dispatcher.UIThread.RunJobs();
        var noAuthNote = authEditor.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "NoAuthNote");
        Assert.True(noAuthNote.IsVisible);
        Assert.False(inheritPanel.IsVisible);
        Assert.False(authDot.IsVisible);

        // Switch to Bearer
        typePicker.SelectedItem = AuthType.Bearer;
        Dispatcher.UIThread.RunJobs();
        Assert.True(authDot.IsVisible);
        var tokenBox = authEditor.GetVisualDescendants().OfType<VariableTextBox>().First(b => b.Name == "AuthTokenBox");
        tokenBox.Text = "my-secret-bearer-token";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("my-secret-bearer-token", vm.Editor.Auth.Token);

        // Switch to Basic
        typePicker.SelectedItem = AuthType.Basic;
        Dispatcher.UIThread.RunJobs();
        var userBox = authEditor.GetVisualDescendants().OfType<VariableTextBox>().First(b => b.Name == "AuthUserBox");
        userBox.Text = "admin";
        var passMasked = authEditor.GetVisualDescendants().OfType<TextBox>().First(b => b.Name == "AuthPassMasked");
        passMasked.Text = "p4ssw0rd";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("admin", vm.Editor.Auth.User);
        Assert.Equal("p4ssw0rd", vm.Editor.Auth.Pass);

        // Show password toggle
        var showCheck = authEditor.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "ShowPasswordCheck");
        var passUnmasked = authEditor.GetVisualDescendants().OfType<VariableTextBox>().First(b => b.Name == "AuthPassBox");
        Assert.True(passMasked.IsVisible);
        Assert.False(passUnmasked.IsVisible);

        showCheck.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(passMasked.IsVisible);
        Assert.True(passUnmasked.IsVisible);
        Assert.Equal("p4ssw0rd", passUnmasked.Text);

        // Switch back to Bearer: token was kept!
        typePicker.SelectedItem = AuthType.Bearer;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("my-secret-bearer-token", tokenBox.Text);

        window.Close();
    }

    [AvaloniaFact]
    public void Api_Key_auth_shows_its_name_value_and_query_fields_and_they_edit_the_request() // #183
    {
        var (window, vm) = Shown();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 2; // Authorization
        Dispatcher.UIThread.RunJobs();
        var authEditor = window.FindControl<AuthEditor>("RequestAuth")!;
        authEditor.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "AuthTypePicker").SelectedItem = AuthType.ApiKey;
        Dispatcher.UIThread.RunJobs();

        T Field<T>(string name) where T : Control =>
            authEditor.GetVisualDescendants().OfType<T>().SingleOrDefault(c => c.Name == name && c.IsEffectivelyVisible)
            ?? throw new Xunit.Sdk.XunitException($"{name} is not shown for API Key auth");
        Field<VariableTextBox>("ApiKeyNameBox").Text = "X-Api-Key";
        Field<VariableTextBox>("ApiKeyValueBox").Text = "k-123";
        Field<CheckBox>("ApiKeyInQueryCheck").IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(("X-Api-Key", "k-123", true), (vm.Editor.Auth.KeyName, vm.Editor.Auth.KeyValue, vm.Editor.Auth.InQuery));
        window.Close();
    }

    [AvaloniaFact]
    public void Body_tab_switches_between_raw_urlencoded_and_formdata_without_losing_data()
    {
        var (window, vm) = Shown();
        var tabs = window.FindControl<TabControl>("RequestTabs")!;
        tabs.SelectedIndex = 3; // Body
        Dispatcher.UIThread.RunJobs();

        var bodyDot = window.FindControl<Ellipse>("BodyDot")!;
        var rawBox = window.FindControl<CodeEditor>("RawBodyBox")!;
        var urlEncodedGrid = window.FindControl<KeyValueGrid>("UrlEncodedGrid")!;
        var formDataGrid = window.FindControl<KeyValueGrid>("FormDataGrid")!;
        var typePicker = window.FindControl<ComboBox>("BodyTypePicker")!;
        var beautifyBtn = window.FindControl<Button>("BeautifyButton")!;

        // Default Raw with text from TestShell
        Assert.True(rawBox.IsVisible);
        Assert.False(urlEncodedGrid.IsVisible);
        Assert.False(formDataGrid.IsVisible);
        Assert.True(bodyDot.IsVisible);

        // Beautify unformatted JSON
        vm.Editor.Body = "{\"a\":1,\"b\":2}";
        vm.Editor.RawLanguage = RawLanguage.Json;
        Dispatcher.UIThread.RunJobs();

        Click(beautifyBtn);
        Assert.Contains("\n", vm.Editor.Body);
        Assert.NotEmpty(vm.Editor.BeautifyMessage);

        // Switch to UrlEncoded
        typePicker.SelectedItem = BodyType.UrlEncoded;
        Dispatcher.UIThread.RunJobs();
        Assert.False(rawBox.IsVisible);
        Assert.True(urlEncodedGrid.IsVisible);

        vm.Editor.UrlEncodedFields.Add(new KeyValue { Key = "field1", Value = "val1", Enabled = true });
        Dispatcher.UIThread.RunJobs();

        // Switch to FormData
        typePicker.SelectedItem = BodyType.FormData;
        Dispatcher.UIThread.RunJobs();
        Assert.True(formDataGrid.IsVisible);

        vm.Editor.FormDataFields.Add(new FormField { Key = "upload", Value = "photo.png", IsFile = true, Enabled = true });
        Dispatcher.UIThread.RunJobs();

        // Switch to Binary
        var binaryPanel = window.FindControl<StackPanel>("BinaryPanel")!;
        var binaryBox = window.FindControl<TextBox>("BinaryFilePathBox")!;
        var binaryBrowse = window.FindControl<Button>("BrowseBinaryFileButton")!;
        var binaryMime = window.FindControl<TextBlock>("BinaryMimeTypeText")!;
        typePicker.SelectedItem = BodyType.Binary;
        Dispatcher.UIThread.RunJobs();
        Assert.True(binaryPanel.IsVisible);
        Assert.False(formDataGrid.IsVisible);
        vm.AskBinaryFilePathAsync = () => Task.FromResult<string?>("/tmp/image.png");
        Click(binaryBrowse);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("/tmp/image.png", binaryBox.Text);
        Assert.Equal("/tmp/image.png", vm.Editor.BinaryFilePath);
        Assert.Equal("image/png", binaryMime.Text);

        // Switch back to Raw: body string was preserved!
        typePicker.SelectedItem = BodyType.Raw;
        Dispatcher.UIThread.RunJobs();
        Assert.True(rawBox.IsVisible);
        Assert.Contains("\"a\":", rawBox.Text);

        window.Close();
    }

    [AvaloniaFact]
    public void Scripts_tab_shows_editors_and_marks_dot_indicator()
    {
        var (window, vm) = Shown();
        var tabs = window.FindControl<TabControl>("RequestTabs")!;
        tabs.SelectedIndex = 4; // Scripts
        Dispatcher.UIThread.RunJobs();

        var scriptsDot = window.FindControl<Ellipse>("ScriptsDot")!;
        var preBox = window.FindControl<CodeEditor>("PreRequestScriptBox")!;
        var postBox = window.FindControl<CodeEditor>("PostResponseScriptBox")!;

        Assert.False(scriptsDot.IsVisible);

        vm.Editor.PreRequestScript = "gm.environment.set('token', 'abc');";
        Dispatcher.UIThread.RunJobs();

        Assert.True(scriptsDot.IsVisible);
        Assert.Equal("gm.environment.set('token', 'abc');", preBox.Text);

        vm.Editor.PostResponseScript = "gm.test('status is 200', () => gm.response.to.have.status(200));";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("gm.test('status is 200', () => gm.response.to.have.status(200));", postBox.Text);

        window.Close();
    }

    [AvaloniaFact]
    public void Curl_paste_into_UrlBox_imports_method_url_headers_and_body()
    {
        var (window, vm) = Shown();
        var urlBox = window.FindControl<VariableTextBox>("UrlBox")!;

        var curlCommand = "curl -X POST https://api.example.com/items -H 'Content-Type: application/json' -H 'X-Key: 123' -d '{\"item\":\"gadget\"}'";

        // Setting curl text directly on UrlBox or calling ImportCurl
        var imported = urlBox.ImportCurl!(curlCommand);
        Dispatcher.UIThread.RunJobs();

        Assert.True(imported);
        Assert.Equal("POST", vm.Editor.Method);
        Assert.Equal("https://api.example.com/items", vm.Editor.Url);
        Assert.Contains(vm.Editor.Headers, h => h.Key == "X-Key" && h.Value == "123");
        Assert.Contains("gadget", vm.Editor.Body);

        window.Close();
    }

    [AvaloniaFact]
    public async Task Save_on_stored_request_overwrites_silently()
    {
        var (window, vm) = Shown();

        // Create a stored request in a collection
        var col = vm.Collections.Create("Test Collection");
        var stored = vm.Collections.AddTo(col, new RequestDef { Name = "Stored Request", Url = "https://example.com/orig" });

        var tab = vm.Tabs.Selected;
        tab.Origin = stored;
        tab.Editor.Url = "https://example.com/orig";
        tab.Editor.Name = "Stored Request";
        Dispatcher.UIThread.RunJobs();

        // Edit URL and click Save
        tab.Editor.Url = "https://example.com/updated";
        var saveBtn = window.FindControl<Button>("SaveButton")!;
        Click(saveBtn);
        Dispatcher.UIThread.RunJobs();

        // Origin was overwritten silently
        Assert.Equal("https://example.com/updated", stored.Url);

        window.Close();
    }

    [AvaloniaFact]
    public async Task Save_on_unsaved_request_prompts_dialog_and_saves_into_target()
    {
        var (window, vm) = Shown();
        var col = vm.Collections.Create("My Collection");

        var tab = vm.Tabs.Selected;
        tab.Origin = null; // unsaved
        tab.Editor.Url = "https://api.example.com/new";
        tab.Editor.Name = "New Request";

        var saveBtn = window.FindControl<Button>("SaveButton")!;

        // Hook into SaveRequestDialog when it opens
        bool answered = false;
        void OnWindowOpened(object? sender, EventArgs e)
        {
            if (sender is SaveRequestDialog dlg && !answered)
            {
                answered = true;
                dlg.Opened -= OnWindowOpened;
                var saveInDlg = dlg.GetVisualDescendants().OfType<Button>().First(b => b.Name == "SaveButton");
                Click(saveInDlg);
            }
        }

        // Catch the owned dialog when shown
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == nameof(Window.OwnedWindows))
            {
                if (window.OwnedWindows.OfType<SaveRequestDialog>().FirstOrDefault() is { } dlg && !answered)
                {
                    answered = true;
                    var saveInDlg = dlg.GetVisualDescendants().OfType<Button>().First(b => b.Name == "SaveButton");
                    Click(saveInDlg);
                }
            }
        };

        // Click Save -> calls SaveAs -> opens dialog
        Click(saveBtn);

        // Handle dialog answering if still open
        if (window.OwnedWindows.OfType<SaveRequestDialog>().FirstOrDefault() is { } openDlg)
        {
            var saveInDlg = openDlg.GetVisualDescendants().OfType<Button>().First(b => b.Name == "SaveButton");
            Click(saveInDlg);
        }

        Dispatcher.UIThread.RunJobs();

        Assert.NotNull(tab.Origin);
        Assert.Contains(col.Requests, r => r.Name == "New Request");

        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(AuthType.OAuth1, "OAuth1Section")]
    [InlineData(AuthType.OAuth2, "OAuth2Section")]
    [InlineData(AuthType.Digest, "DigestSection")]
    [InlineData(AuthType.Aws, "AwsSection")]
    [InlineData(AuthType.Ntlm, "NtlmSection")]
    [InlineData(AuthType.Hawk, "HawkSection")]
    public void Authorization_tab_shows_new_auth_sections(AuthType type, string expectedSection)
    {
        var (window, _) = Shown();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 2;
        Dispatcher.UIThread.RunJobs();

        var authEditor = window.FindControl<AuthEditor>("RequestAuth")!;
        var authDot = window.FindControl<Ellipse>("AuthDot")!;
        var typePicker = authEditor.GetVisualDescendants().OfType<ComboBox>().First(c => c.Name == "AuthTypePicker");

        typePicker.SelectedItem = type;
        Dispatcher.UIThread.RunJobs();

        Assert.True(authDot.IsVisible);
        var desc = authEditor.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "AuthTypeDescriptionText");
        Assert.False(string.IsNullOrWhiteSpace(desc.Text));
        string[] allSections = ["BearerSection", "BasicSection", "ApiKeySection", "OAuth1Section", "OAuth2Section", "DigestSection", "AwsSection", "NtlmSection", "HawkSection"];
        foreach (var name in allSections)
        {
            var sec = authEditor.GetVisualDescendants().OfType<StackPanel>().First(p => p.Name == name);
            Assert.Equal(name == expectedSection, sec.IsVisible);
        }

        window.Close();
    }

    [AvaloniaFact]
    public void Url_and_params_grid_stay_in_two_way_sync()
    {
        var (window, vm) = Shown();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();

        var urlBox = window.FindControl<VariableTextBox>("UrlBox")!;
        var paramsGrid = window.FindControl<KeyValueGrid>("ParamsGrid")!;
        var paramsDot = window.FindControl<Ellipse>("ParamsDot")!;

        // Editing URL updates ParamsGrid and ParamsDot
        urlBox.Text = "https://api.example.com/items?a=1&b=2";
        Dispatcher.UIThread.RunJobs();

        Assert.True(paramsDot.IsVisible);
        Assert.Equal(2, vm.Editor.Params.Count);
        var valueBoxes = paramsGrid.GetVisualDescendants().OfType<VariableTextBox>()
            .Where(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Value").ToArray();
        Assert.Equal(2, valueBoxes.Length);
        Assert.Equal("1", valueBoxes[0].Text);
        Assert.Equal("2", valueBoxes[1].Text);

        // Editing a cell in ParamsGrid updates UrlBox
        valueBoxes[0].Text = "99";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("https://api.example.com/items?a=99&b=2", urlBox.Text);

        // Unchecking a row removes it from UrlBox while keeping the row in ParamsGrid
        var checks = paramsGrid.GetVisualDescendants().OfType<CheckBox>()
            .Where(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Enable row").ToArray();
        checks[1].IsChecked = false;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("https://api.example.com/items?a=99", urlBox.Text);
        Assert.Equal(2, vm.Editor.Params.Count);

        window.Close();
    }
}

// #212: Enter in the URL box sends, as in Postman; Enter that picks a {{variable}} suggestion does not.
/// <summary>#221: the body-type picker reads Postman's names, on screen and to a screen reader.</summary>
public class BodyTypeLabelTests
{
    [AvaloniaFact]
    public void Body_type_picker_shows_postman_names()
    {
        var window = TestShell.NewWindow(out _);
        window.Show();
        window.FindControl<TabControl>("RequestTabs")!.SelectedIndex = 3; // Body
        Dispatcher.UIThread.RunJobs();
        var picker = window.FindControl<ComboBox>("BodyTypePicker")!;

        picker.IsDropDownOpen = true;
        Dispatcher.UIThread.RunJobs();
        var items = picker.GetRealizedContainers().OfType<ComboBoxItem>().ToList();

        string[] expected = ["raw", "x-www-form-urlencoded", "form-data", "GraphQL", "binary"];
        Assert.Equal(expected, items.Select(i => i.GetVisualDescendants().OfType<TextBlock>().First().Text));
        Assert.Equal(expected, items.Select(AutomationProperties.GetName));
        window.Close();
    }
}

public class UrlBoxEnterTests
{
    static async Task<bool> SentWithin(MainViewModel vm, int ms = 5000)
    {
        for (var waited = 0; waited < ms && vm.History.Items.Count == 0; waited += 20)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        return vm.History.Items.Count > 0;
    }

    [AvaloniaFact]
    public async Task Enter_in_the_url_box_sends_the_request()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        url.Focus();
        url.Text = "http://127.0.0.1:1/enter";   // refused at once: the send ends quickly and lands in History
        Dispatcher.UIThread.RunJobs();

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.True(await SentWithin(vm));
        Assert.Equal("http://127.0.0.1:1/enter", vm.History.Items[0].Url);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ctrl_enter_in_the_url_box_still_sends()
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        url.Focus();
        url.Text = "http://127.0.0.1:1/ctrl-enter";
        Dispatcher.UIThread.RunJobs();

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Control);

        Assert.True(await SentWithin(vm));
        Assert.Single(vm.History.Items);   // once, not by both the box and the window's Ctrl+Enter
        window.Close();
    }

    [AvaloniaFact]
    public async Task Enter_that_picks_a_variable_suggestion_does_not_send()
    {
        var window = TestShell.NewWindow(out var vm);
        vm.Variables.Globals.Add(new Variable { Key = "userId", Value = "7" });
        window.Show();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        url.Focus();
        url.Text = "http://127.0.0.1:1/?q={{us";
        url.CaretIndex = url.Text.Length;
        url.Suggest();
        Assert.True(url.SuggestionsOpen);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        Assert.Equal("http://127.0.0.1:1/?q={{userId}}", url.Text);
        Assert.False(await SentWithin(vm, 500));
        window.Close();
    }

    // QA-069: suggestions follow what was typed, read after the caret moves, and {{$ offers the dynamic names
    [AvaloniaFact]
    public void Typing_a_variable_suggests_from_what_was_just_typed()
    {
        var window = TestShell.NewWindow(out var vm);
        vm.Variables.Globals.Add(new Variable { Key = "host", Value = "h" });
        window.Show();
        var url = window.FindControl<VariableTextBox>("UrlBox")!;
        url.Focus();
        Dispatcher.UIThread.RunJobs();

        string[] TypeAndList(string keys)
        {
            foreach (var key in keys) window.KeyTextInput(key.ToString());   // one key at a time, as typed
            Dispatcher.UIThread.RunJobs();
            return url.SuggestionsOpen ? url.Suggestions.Items.Cast<string>().ToArray() : [];
        }

        Assert.Contains("host", TypeAndList("x{{"));
        Assert.Equal(["host"], TypeAndList("h"));
        url.Text = "";
        Assert.Contains("$guid", TypeAndList("{{$"));
        Assert.Equal(["$timestamp"], TypeAndList("t"));

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("{{$timestamp}}", url.Text);
        window.Close();
    }
}
