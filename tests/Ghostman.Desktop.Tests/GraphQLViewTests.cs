using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Models;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>The GraphQL tab in the real window (ADR 0094).</summary>
public class GraphQLViewTests
{
    const string Sdl = "type Query { \"All people\" users(first: Int): [User!]! } type User { id: ID! name: String }";

    static (MainWindow Window, RequestWorkspaceView Workspace, GraphQLView View, RequestTabViewModel Tab) Open(string query = "", bool schema = false)
    {
        var window = TestShell.NewWindow(out var vm);
        window.Show();
        vm.Tabs.NewGraphQLCommand.Execute(null);
        var tab = vm.Tabs.Selected;
        tab.Editor.GraphQLQuery = query;
        if (schema)
        {
            var path = Path.GetTempFileName();
            File.WriteAllText(path, Sdl);
            vm.AskGraphQLSchemaPathAsync = () => Task.FromResult<string?>(path);
            tab.GraphQL!.UseFileCommand.Execute(null);
            for (var i = 0; i < 200 && !tab.GraphQL.HasSchema; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
            File.Delete(path);
            Assert.True(tab.GraphQL.HasSchema, tab.GraphQL.SchemaStatus);
        }
        Dispatcher.UIThread.RunJobs();
        var workspace = window.GetVisualDescendants().OfType<RequestWorkspaceView>().First();
        return (window, workspace, workspace.FindControl<GraphQLView>("GraphQLPanel")!, tab);
    }

    [AvaloniaFact]
    public void New_GraphQL_request_opens_on_its_query()
    {
        var (window, workspace, view, tab) = Open();

        Assert.Equal("RequestBodyTab", (workspace.FindControl<TabControl>("RequestTabs")!.SelectedItem as TabItem)!.Name);
        Assert.Equal("GraphQL", workspace.FindControl<TextBlock>("ProtocolLabel")!.Text);
        Assert.True(view.IsEffectivelyVisible);
        Assert.Same(tab.GraphQL, view.DataContext);
        Assert.True(view.FindControl<CodeEditor>("GraphQLQueryBox")!.Bounds.Height > 40);
        Assert.False(workspace.FindControl<ComboBox>("GraphQLOperationPicker")!.IsVisible);

        tab.Editor.BodyType = BodyType.Raw;   // and back to a plain request with the picker
        Dispatcher.UIThread.RunJobs();
        Assert.False(view.IsEffectivelyVisible);
        Assert.True(workspace.FindControl<CodeEditor>("RawBodyBox")!.IsEffectivelyVisible);
        Assert.Equal("HTTP", workspace.FindControl<TextBlock>("ProtocolLabel")!.Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Each_tab_keeps_its_own_query_and_undo_history()
    {
        var (window, _, view, first) = Open("{ first }");
        var box = view.FindControl<CodeEditor>("GraphQLQueryBox")!;
        var vm = (MainViewModel)window.DataContext!;
        vm.Tabs.NewGraphQLCommand.Execute(null);
        vm.Tabs.Selected.Editor.GraphQLQuery = "{ second }";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("{ second }", box.Text);

        vm.Tabs.Selected = first;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("{ first }", box.Text);
        box.Undo();
        Assert.Equal("{ first }", box.Text);
        Assert.Equal("{ second }", vm.Tabs.Items[^1].Editor.GraphQLQuery);
        window.Close();
    }

    [AvaloniaFact]
    public void Typing_offers_the_fields_that_fit_and_hover_explains_them()
    {
        var (window, _, view, tab) = Open("{ us }", schema: true);
        var box = view.FindControl<CodeEditor>("GraphQLQueryBox")!;
        box.TextArea.Focus();
        box.CaretIndex = 4;
        window.KeyTextInput("e");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["users"], box.OfferedScriptSuggestions);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("{ users }", tab.Editor.GraphQLQuery);
        Assert.Contains("All people", box.AboutOffset(3));
        Assert.Contains("fields", box.AboutOffset(3) + string.Join(' ', tab.GraphQL!.Problems.Select(p => p.Message)));   // users needs a selection
        Assert.True(view.FindControl<Border>("GraphQLProblemsPanel")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void Explorer_check_boxes_edit_the_query_by_mouse_and_by_keyboard()
    {
        var (window, _, view, tab) = Open(schema: true);
        view.FindControl<TabControl>("GraphQLSideTabs")!.SelectedItem = view.FindControl<TabItem>("GraphQLSchemaTab");
        Dispatcher.UIThread.RunJobs();
        var tree = view.FindControl<TreeLineList>("GraphQLExplorer")!;
        var users = tab.GraphQL!.Rows.First(r => r.Name == "users");
        var row = (TreeLineRow)tree.ContainerFromItem(users)!;
        var check = row.GetVisualDescendants().OfType<CheckBox>().Single();
        Assert.True(check.IsEffectivelyVisible);

        check.IsChecked = true;
        Assert.Contains("users {", tab.Editor.GraphQLQuery);

        tree.SelectedItem = users;
        row.Focus();
        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("", tab.Editor.GraphQLQuery);
        Assert.False(check.IsChecked);
        Assert.Equal("All people", view.FindControl<SelectableTextBlock>("GraphQLNodeDescription")!.Text);

        tab.Editor.GraphQLQuery = "{ nope(";   // a refused tick goes back
        check.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.False(check.IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public void Clicking_a_problem_takes_the_caret_to_it_and_problems_are_drawn()
    {
        var (window, _, view, tab) = Open("{\n  users(frst: 1) { id }\n}", schema: true);
        var list = view.FindControl<ListBox>("GraphQLProblemsList")!;
        list.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(tab.GraphQL!.Problems[0].Start, view.FindControl<CodeEditor>("GraphQLQueryBox")!.CaretIndex);
        Assert.NotNull(window.CaptureRenderedFrame());   // the underline renderer runs
        window.Close();
    }

    [AvaloniaFact]
    public void Several_operations_show_the_picker()
    {
        var (window, workspace, _, tab) = Open("query A { a } query B { b }");
        var picker = workspace.FindControl<ComboBox>("GraphQLOperationPicker")!;
        Assert.True(picker.IsEffectivelyVisible);
        picker.SelectedItem = "B";
        Assert.Equal("B", tab.Editor.Request.GraphQLOperation);
        tab.Editor.GraphQLQuery = "query A { a } query B { b } query C { c }";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("B", picker.SelectedItem);
        window.Close();
    }

    [AvaloniaFact]
    public void Messages_tab_comes_up_with_a_stream_and_goes_with_the_next_send()
    {
        var (window, workspace, _, tab) = Open();
        var tabs = workspace.FindControl<TabControl>("ResponseTabs")!;
        var messages = workspace.FindControl<TabItem>("ResponseMessagesTab")!;
        Assert.False(messages.IsVisible);

        var show = tab.Response.ReceiveStream();
        show(new(StreamEventKind.Connected, "Connected", DateTime.Now));
        show(new(StreamEventKind.Message, """{"data":{"n":1}}""", DateTime.Now));
        tab.Response.ShowArrived();
        Dispatcher.UIThread.RunJobs();
        Assert.True(messages.IsVisible);
        Assert.Same(messages, tabs.SelectedItem);
        Assert.Equal(2, workspace.FindControl<ListBox>("StreamMessagesList")!.ItemCount);

        tab.Response.SelectedMessage = tab.Response.Messages[1];
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("\"n\": 1", workspace.FindControl<CodeEditor>("StreamMessageBox")!.Text);

        tab.Response.Notice = "1 GraphQL error: x";
        tab.Response.BeginSend();
        Assert.Equal("", tab.Response.Notice);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(workspace.FindControl<TabItem>("ResponseBodyTab"), tabs.SelectedItem);
        window.Close();
    }

    [AvaloniaFact]
    public void GraphQL_settings_and_files_are_there_for_GraphQL_only()
    {
        var (window, workspace, view, tab) = Open();
        workspace.FindControl<TabControl>("RequestTabs")!.SelectedItem = workspace.FindControl<TabItem>("RequestSettingsTab");
        Dispatcher.UIThread.RunJobs();
        var panel = workspace.FindControl<StackPanel>("GraphQLSettings")!;
        Assert.True(panel.IsEffectivelyVisible);
        workspace.FindControl<ComboBox>("GraphQLTransportPicker")!.SelectedIndex = 1;
        Assert.Equal(GraphQLTransport.WebSocket, tab.Editor.Request.GraphQLTransport);
        tab.Editor.BodyType = BodyType.Raw;
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.IsEffectivelyVisible);
        tab.Editor.BodyType = BodyType.GraphQL;

        workspace.FindControl<TabControl>("RequestTabs")!.SelectedItem = workspace.FindControl<TabItem>("RequestBodyTab");
        view.FindControl<TabControl>("GraphQLSideTabs")!.SelectedItem = view.FindControl<TabItem>("GraphQLFilesTab");
        Dispatcher.UIThread.RunJobs();
        view.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "+ Add file").RaiseEvent(new(Button.ClickEvent));
        Assert.True(Assert.Single(tab.Editor.Request.GraphQLFiles).IsFile);
        Assert.True(tab.IsDirty);
        window.Close();
    }
}
