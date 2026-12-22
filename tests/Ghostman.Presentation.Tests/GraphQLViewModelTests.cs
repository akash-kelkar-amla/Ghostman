using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;
using Ghostman.Core.Tests;
using Ghostman.ViewModels;

namespace Ghostman.Presentation.Tests;

/// <summary>The GraphQL tab's logic (ADR 0094): operations, problems, the schema explorer, live messages.</summary>
public class GraphQLViewModelTests(GraphQLTestServer server) : IClassFixture<GraphQLTestServer>
{
    const string Sdl = """
        type Query { user(id: ID!): User  users(first: Int = 10): [User!]!  old: Int @deprecated(reason: "gone") }
        type Mutation { rename(id: ID!, name: String!): User }
        type Subscription { tick: Int }
        "A person" type User { id: ID!  name: String  friends: [User!]!  role: Role }
        enum Role { ADMIN GUEST }
        """;

    sealed class MemoryStore(AppData data) : IAppDataStore
    {
        public bool ReadOnly => false;
        public string? LoadWarning => null;
        public AppData Load() => data;
        public void Save(AppData d) { }
    }

    readonly Dictionary<string, GraphQLSchema> schemas = new();
    readonly RequestEditorViewModel editor = new() { BodyType = BodyType.GraphQL, Url = "http://api" };

    GraphQLViewModel Vm(Func<RequestDef, CancellationToken, Task<GraphQLSchema>>? load = null, Func<Task<string?>>? ask = null) =>
        new(editor, new GraphQLHost(load ?? ((_, _) => Task.FromResult(GraphQLSchema.FromSdl(Sdl))), r => r.GraphQLSchemaSource ?? r.Url, schemas, ask ?? (() => Task.FromResult<string?>(null))));

    static GraphQLExplorerNode Find(GraphQLViewModel vm, string name) => vm.Rows.First(r => r.Name == name);

    [Fact]
    public async Task Loading_the_schema_fills_the_explorer_and_checks_the_query()
    {
        editor.GraphQLQuery = "{ user(id: 1) { nme } }";
        var vm = Vm();
        Assert.Empty(vm.Problems);   // nothing to check it against yet
        Assert.Equal("Load schema", vm.LoadText);

        await vm.LoadSchemaCommand.ExecuteAsync(null);

        Assert.True(vm.HasSchema);
        Assert.Equal("Refresh", vm.LoadText);
        Assert.Equal(["Queries", "user", "users", "old", "Mutations", "Subscriptions", "Types"], vm.Rows.Select(r => r.Name));
        Assert.Contains("nme", Assert.Single(vm.Problems).Message);
        Assert.StartsWith("Line 1: ", Assert.Single(vm.ProblemLines).Text);
    }

    [Fact]
    public async Task Ticking_fields_and_arguments_edits_the_query_and_the_query_ticks_them()
    {
        var vm = Vm();
        await vm.LoadSchemaCommand.ExecuteAsync(null);

        Find(vm, "users").IsChecked = true;
        Assert.Equal("query {\n  users {\n    id\n  }\n}\n", editor.GraphQLQuery);
        Assert.True(Find(vm, "users").IsChecked);

        Find(vm, "users").IsExpanded = true;
        Assert.True(Find(vm, "id").IsChecked);
        Find(vm, "first").IsChecked = true;
        Assert.Contains("users(first: 0)", editor.GraphQLQuery);

        editor.GraphQLQuery = "{ users { name } }";   // typed by hand
        Assert.False(Find(vm, "first").IsChecked);
        Assert.False(Find(vm, "id").IsChecked);
        Assert.True(Find(vm, "name").IsChecked);

        Find(vm, "users").IsChecked = false;
        Assert.Equal("", editor.GraphQLQuery);
    }

    [Fact]
    public async Task A_tick_that_cannot_be_applied_goes_back_and_says_why()
    {
        var vm = Vm();
        await vm.LoadSchemaCommand.ExecuteAsync(null);
        editor.GraphQLQuery = "{ user(";

        Find(vm, "users").IsChecked = true;

        Assert.False(Find(vm, "users").IsChecked);
        Assert.Equal("{ user(", editor.GraphQLQuery);
        Assert.Contains("syntax error", vm.SchemaStatus);
    }

    [Fact]
    public async Task Ticking_a_mutation_next_to_a_query_makes_it_the_operation_to_run()
    {
        editor.GraphQLQuery = "query A { users { id } }";
        var vm = Vm();
        await vm.LoadSchemaCommand.ExecuteAsync(null);
        Assert.False(vm.HasOperationChoice);

        Find(vm, "Mutations").IsExpanded = true;
        Find(vm, "rename").IsChecked = true;

        Assert.True(vm.HasOperationChoice);
        Assert.Equal(["A", "Rename"], vm.OperationNames);
        Assert.Equal("Rename", vm.SelectedOperation);
        Assert.Equal("Rename", editor.Request.GraphQLOperation);
    }

    [Fact]
    public async Task The_types_a_query_uses_follow_it_for_the_AI_prompts()
    {
        var vm = Vm();
        editor.GraphQLQuery = "{ old }";
        Assert.Null(editor.Request.GraphQLTypes);
        await vm.LoadSchemaCommand.ExecuteAsync(null);
        Assert.Equal("type Query {\n  old: Int\n}", editor.Request.GraphQLTypes);
        editor.GraphQLQuery = "{ users { id } }";
        Assert.Contains("type User {", editor.Request.GraphQLTypes);
    }

    [Fact]
    public async Task Search_finds_fields_and_the_types_that_have_them()
    {
        var vm = Vm();
        await vm.LoadSchemaCommand.ExecuteAsync(null);

        vm.ExplorerSearch = "friend";
        Assert.Equal(["Types", "User", "friends"], vm.Rows.Select(r => r.Name));

        vm.ExplorerSearch = "role";
        Assert.Equal(["Types", "Role", "User", "role"], vm.Rows.Select(r => r.Name));

        vm.ExplorerSearch = "";
        Assert.Equal("gone", Find(vm, "old").Deprecated);
    }

    [Fact]
    public void Several_operations_without_a_choice_are_a_problem_until_one_is_picked()
    {
        editor.GraphQLQuery = "query A { a } query B { b }";
        var vm = Vm();
        Assert.True(vm.HasOperationChoice);
        Assert.Null(vm.SelectedOperation);
        Assert.Contains(vm.ProblemLines, p => p.Text.Contains("Choose which operation"));

        vm.SelectedOperation = "B";
        vm.SelectedOperation = null;   // the picker clearing itself
        Assert.Equal("B", vm.SelectedOperation);
        Assert.False(vm.HasProblems);
    }

    [Fact]
    public void Fill_variables_and_Beautify_work_on_both_boxes()
    {
        editor.GraphQLQuery = "query A($n:Int!,$s:String){a(n:$n,s:$s)}";
        editor.GraphQLVariables = """{"n":5}""";
        Vm().FillVariablesCommand.Execute(null);
        Assert.Equal("{\n  \"n\": 5,\n  \"s\": \"\"\n}", editor.GraphQLVariables);

        editor.GraphQLVariables = """{"n":5}""";
        editor.BeautifyCommand.Execute(null);
        Assert.Contains("\n  a(n: $n, s: $s)\n", editor.GraphQLQuery);
        Assert.Equal("{\n  \"n\": 5\n}", editor.GraphQLVariables);
        Assert.Contains("GraphQL", editor.BeautifyMessage);
    }

    [Fact]
    public async Task A_schema_is_shared_by_address_and_a_failed_load_says_why()
    {
        var first = Vm();
        await first.LoadSchemaCommand.ExecuteAsync(null);
        Assert.True(Vm().HasSchema);   // another tab at the same address

        editor.Url = "http://other";
        Assert.False(first.HasSchema);
        Assert.Empty(first.Rows);
        editor.Url = "http://api";
        Assert.True(first.HasSchema);

        editor.Url = "http://broken";
        var failing = Vm((_, _) => throw new FormatException("introspection is off"));
        await failing.LoadSchemaCommand.ExecuteAsync(null);
        Assert.Equal("introspection is off", failing.SchemaStatus);
        Assert.False(failing.IsLoadingSchema);
    }

    [Fact]
    public async Task Use_file_loads_it_and_Use_introspection_goes_back()
    {
        var vm = Vm(ask: () => Task.FromResult<string?>(@"C:\s.graphql"));
        Assert.False(vm.UseIntrospectionCommand.CanExecute(null));

        await vm.UseFileCommand.ExecuteAsync(null);
        Assert.True(vm.HasSchema);
        Assert.Equal(@"C:\s.graphql", editor.Request.GraphQLSchemaSource);

        vm.UseIntrospectionCommand.Execute(null);
        Assert.Null(editor.Request.GraphQLSchemaSource);
        Assert.False(vm.HasSchema);
    }

    [Fact]
    public void New_GraphQL_opens_a_POST_with_a_GraphQL_body_and_marks_edits()
    {
        var main = new MainViewModel(new MemoryStore(new AppData()), new RequestExecutor());
        main.Tabs.NewGraphQLCommand.Execute(null);
        var tab = main.Tabs.Selected;

        Assert.True(tab.IsGraphQL);
        Assert.Equal(("POST", "GQL", "GraphQL", "Query"), (tab.Editor.Method, tab.Badge, tab.Protocol, tab.Editor.BodyTabTitle));
        Assert.NotNull(tab.GraphQL);
        Assert.False(tab.IsDirty);
        Assert.False(tab.Editor.HasSettings);

        tab.Editor.GraphQLTransportChoice = 3;
        Assert.True(tab.IsDirty);
        Assert.True(tab.Editor.HasSettings);
        Assert.Equal(GraphQLTransport.ServerSentEvents, tab.Editor.Request.GraphQLTransport);
        Assert.Equal(Enum.GetValues<GraphQLTransport>().Length, RequestEditorViewModel.GraphQLTransports.Count);

        tab.Editor.BodyType = BodyType.Raw;
        Assert.False(tab.IsGraphQL);
        Assert.Null(tab.GraphQL);
        Assert.Equal("POST", tab.Badge);
    }

    [Fact]
    public async Task A_subscription_shows_messages_while_it_runs_and_Stop_keeps_them()
    {
        SynchronizationContext.SetSynchronizationContext(null);   // xUnit's runs posts side by side; a window's runs them in order
        var main = new MainViewModel(new MemoryStore(new AppData()), new RequestExecutor());
        main.Tabs.NewGraphQLCommand.Execute(null);
        var tab = main.Tabs.Selected;
        tab.Editor.Url = server.Url + "/ws/forever";
        tab.Editor.GraphQLQuery = "subscription { n }";

        var sending = tab.SendCommand.ExecuteAsync(null);
        for (var i = 0; i < 500 && tab.Response.MessagesHeader != "Messages (2)"; i++) await Task.Delay(10);
        Assert.Equal("Messages (2)", tab.Response.MessagesHeader);
        Assert.True(tab.IsSending);
        Assert.Equal("Stop", tab.Response.CancelText);
        Assert.StartsWith("Receiving...", tab.Response.Status);

        tab.CancelCommand.Execute(null);
        await sending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(["Connected", "Message", "Message", "Closed"], tab.Response.Messages.Select(m => m.Kind));
        Assert.Equal(2, System.Text.Json.Nodes.JsonNode.Parse(tab.Response.Last!.Body)!.AsArray().Count);
        tab.Response.SelectedMessage = tab.Response.Messages[1];
        Assert.Contains("\"n\": 1", tab.Response.SelectedMessageText);
        tab.Response.Clear();
        Assert.False(tab.Response.IsStream);
    }

    RequestTabViewModel Tab(string path, string query)
    {
        SynchronizationContext.SetSynchronizationContext(null);
        var main = new MainViewModel(new MemoryStore(new AppData()), new RequestExecutor());
        main.Tabs.NewGraphQLCommand.Execute(null);
        main.Tabs.Selected.Editor.Url = server.Url + path;
        main.Tabs.Selected.Editor.GraphQLQuery = query;
        return main.Tabs.Selected;
    }

    [Fact]
    public async Task Closing_the_tab_ends_its_subscription()
    {
        var tab = Tab("/ws/forever", "subscription { n }");
        var sending = tab.SendCommand.ExecuteAsync(null);
        for (var i = 0; i < 500 && !tab.Response.IsStream; i++) await Task.Delay(10);
        tab.Unhook();   // what closing a tab does
        await sending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(tab.IsSending);
    }

    [Fact]
    public async Task A_flood_of_messages_is_shown_in_a_few_rounds()
    {
        var tab = Tab("/ws/flood", "subscription { n }");
        var rounds = 0;
        tab.Response.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ResponseViewModel.MessagesHeader)) rounds++; };
        await tab.SendCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal("Messages (9000)", tab.Response.MessagesHeader);
        Assert.StartsWith("Closed   9000 messages   ", tab.Response.Status);
        Assert.InRange(rounds, 1, 1000);
    }

    [Fact]
    public async Task A_deferred_query_ends_on_its_status_and_a_stopped_one_says_it_is_incomplete()
    {
        var whole = Tab("/defer", "{ user { id ... @defer { name } } }");
        await whole.SendCommand.ExecuteAsync(null);
        Assert.StartsWith("200 OK", whole.Response.Status);
        Assert.Equal(3, whole.Response.Messages.Count);

        var stopped = Tab("/defer-stuck", "{ user { id ... @defer { name } } }");
        var sending = stopped.SendCommand.ExecuteAsync(null);
        for (var i = 0; i < 500 && !stopped.Response.IsStream; i++) await Task.Delay(10);
        stopped.CancelCommand.Execute(null);
        await sending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.StartsWith("200 OK", stopped.Response.Status);
        Assert.Equal("Incomplete: Stopped before the last part.", stopped.Response.Notice);
    }

    [Fact]
    public async Task Errors_in_a_200_response_are_named_beside_the_status()
    {
        var main = new MainViewModel(new MemoryStore(new AppData()), new RequestExecutor());
        main.Tabs.NewGraphQLCommand.Execute(null);
        var tab = main.Tabs.Selected;
        tab.Editor.Url = server.Url + "/no-introspection";
        tab.Editor.GraphQLQuery = "{ a }";
        await tab.SendCommand.ExecuteAsync(null);
        Assert.StartsWith("200", tab.Response.Status);
        Assert.Equal("1 GraphQL error: introspection is off", tab.Response.Notice);
    }

    [Fact]
    public async Task Create_collection_makes_a_request_for_each_root_field_with_the_request_s_auth_on_top()
    {
        var data = new AppData();
        var main = new MainViewModel(new MemoryStore(data), new RequestExecutor());
        main.Tabs.NewGraphQLCommand.Execute(null);
        var tab = main.Tabs.Selected;
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, Sdl);
            main.AskGraphQLSchemaPathAsync = () => Task.FromResult<string?>(path);
            tab.Editor.Name = "Shop";
            tab.Editor.Url = "{{host}}/graphql";
            tab.Editor.Auth.Type = AuthType.Bearer;
            tab.Editor.Auth.Token = "t";
            await tab.GraphQL!.UseFileCommand.ExecuteAsync(null);
            Assert.True(tab.GraphQL.HasSchema, tab.GraphQL.SchemaStatus);

            tab.GraphQL.CreateCollectionCommand.Execute(null);
        }
        finally { File.Delete(path); }

        var made = Assert.Single(data.Collections);
        Assert.Equal("Shop", made.Name);
        Assert.Equal(("t", AuthType.Bearer), (made.Auth!.Token, made.Auth.Type));
        Assert.Equal(["Queries", "Mutations", "Subscriptions"], made.Folders.Select(f => f.Name));
        Assert.Equal(["user", "users", "old", "rename", "tick"], made.Requests.Select(r => r.Name));
        Assert.All(made.Requests, r => Assert.Equal(("{{host}}/graphql", AuthType.Inherit, true), (r.Url, r.Auth.Type, r.IsGraphQL)));
        Assert.StartsWith("mutation Rename($id: ID!, $name: String!)", made.Requests[3].GraphQLQuery);
    }
}
