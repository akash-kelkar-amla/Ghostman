using System.Text.Json;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>Reading, checking, completing and editing GraphQL text (ADR 0094).</summary>
public class GraphQLLanguageTests
{
    internal const string Sdl = """
        "A blog"
        schema { query: Query mutation: Mutation subscription: Subscription }
        interface Node { id: ID! }
        union Hit = User | Post
        enum Role { ADMIN EDITOR "Old" GUEST @deprecated(reason: "gone") }
        input PostInput { title: String! tags: [String!] role: Role = ADMIN }
        input Pick @oneOf { id: ID name: String }
        type User implements Node { id: ID! name: String! role: Role "Newest first" posts(first: Int = 10, after: ID): [Post!]! }
        type Post implements Node { id: ID! title: String author: User! }
        type Other { x: Int }
        type Query { user(id: ID!): User users(role: Role): [User] search(text: String!): [Hit!] node(pick: Pick): Node version: String other: Other }
        type Mutation { addPost(input: PostInput!): Post }
        type Subscription { postAdded(author: ID): Post  tick: Int }
        extend type Query { me: User }
        """;

    static readonly GraphQLSchema Schema = GraphQLSchema.Read(Sdl);

    static string[] Problems(string query) => [.. GraphQLValidator.Check(query, Schema).Select(p => p.Message)];

    // The caret is where | stands.
    static string[] Offered(string query, bool invoked = true)
    {
        var caret = query.IndexOf('|');
        return GraphQLCompletion.Suggest(query.Remove(caret, 1), caret, Schema, invoked)?.Items.Select(i => i.Text).ToArray() ?? [];
    }

    [Theory]
    [InlineData("{ user { id } }", "query:")]
    [InlineData("query A { a } mutation B($x: I = {a: 1}) { b(x: $x) { query } } fragment F on T { c }", "query:A,mutation:B")]
    [InlineData("query A { a } subscription S { s ", "query:A,subscription:S")]
    [InlineData("# query X { a }\nquery {{name}} { a }", "query:{{name}}")]
    public void Operations_are_listed_even_while_typing(string text, string expected) =>
        Assert.Equal(expected, string.Join(",", GraphQLDocuments.Operations(text).Select(o => $"{o.Type}:{o.Name}")));

    [Fact]
    public void Prettify_lays_out_one_field_per_line_and_keeps_comments_and_variables()
    {
        var messy = "query A($id:ID!,$o:PostInput={title:\"x\",tags:[\"a\" \"b\"]}) @live{ # why\n u:user(id:$id, x:{{v}}){...F ...on User@include(if:true){name} id} other{x}} fragment F on User{name}";
        var result = GraphQLDocuments.Prettify(messy);
        Assert.Equal("Formatted as GraphQL.", result.Message);
        Assert.Equal("""
            query A($id: ID!, $o: PostInput = {title: "x", tags: ["a", "b"]}) @live { # why
              u: user(id: $id, x: {{v}}) {
                ...F
                ... on User @include(if: true) {
                  name
                }
                id
              }
              other {
                x
              }
            }

            fragment F on User {
              name
            }

            """.ReplaceLineEndings("\n"), result.Text);
        Assert.Equal(result.Text, GraphQLDocuments.Prettify(result.Text).Text);   // stable
    }

    [Fact]
    public void Prettify_leaves_a_broken_query_alone_and_says_where()
    {
        var result = GraphQLDocuments.Prettify("{\n  user(\n}");
        Assert.Equal("{\n  user(\n}", result.Text);
        Assert.StartsWith("Not valid GraphQL (line 3)", result.Message);
    }

    [Fact]
    public void Introspection_and_sdl_give_the_same_model()
    {
        // Written from the SDL model, as a server would answer.
        static object Ref(GqlTypeRef t) => t.Required ? new { kind = "NON_NULL", name = (string?)null, ofType = (object?)Ref(t with { Required = false }) }
            : t.Item != null ? new { kind = "LIST", name = (string?)null, ofType = (object?)Ref(t.Item) } : new { kind = "SCALAR", name = (string?)t.Name, ofType = (object?)null };
        static object[] Inputs(IEnumerable<GqlInput> list) => [.. list.Select(i => (object)new { name = i.Name, type = Ref(i.Type), defaultValue = i.Default, description = i.Description })];
        var kinds = new Dictionary<GqlKind, string> { [GqlKind.Scalar] = "SCALAR", [GqlKind.Object] = "OBJECT", [GqlKind.Interface] = "INTERFACE", [GqlKind.Union] = "UNION", [GqlKind.Enum] = "ENUM", [GqlKind.Input] = "INPUT_OBJECT" };
        var json = JsonSerializer.Serialize(new { data = new { __schema = new {
            queryType = new { name = "Query" }, mutationType = new { name = "Mutation" }, subscriptionType = new { name = "Subscription" },
            directives = Schema.Directives.Select(d => new { name = d.Name, description = d.Description, locations = d.Locations, args = Inputs(d.Args) }),
            types = Schema.Types.Select(t => new { kind = kinds[t.Kind], name = t.Name, description = t.Description, isOneOf = t.IsOneOf,
                fields = t.Fields.Select(f => new { name = f.Name, description = f.Description, args = Inputs(f.Args), type = Ref(f.Type), isDeprecated = f.Deprecated != null, deprecationReason = f.Deprecated }),
                inputFields = Inputs(t.Inputs), interfaces = t.Interfaces.Select(n => new { name = n }), possibleTypes = t.PossibleTypes.Select(n => new { name = n }),
                enumValues = t.Values.Select(v => new { name = v.Name, description = v.Description, isDeprecated = v.Deprecated != null, deprecationReason = v.Deprecated }) }) } } });

        var read = GraphQLSchema.Read(json);

        static string Dump(GraphQLSchema s) => JsonSerializer.Serialize(new { s.Query, s.Mutation, s.Subscription, s.Directives, s.Types });
        Assert.Equal(Dump(Schema), Dump(read));
        Assert.Equal("posts(first: Int = 10, after: ID): [Post!]!", read.Type("User")!.Field("posts")!.ToString());
        Assert.Equal(["User", "Post"], read.Type("Node")!.PossibleTypes);
        Assert.NotNull(read.Root("query")!.Field("me"));   // from "extend type"
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"data\":null}")]
    [InlineData("{ not json")]
    [InlineData("type Query {")]
    [InlineData("type Lonely { a: Int }")]
    public void A_text_that_is_no_schema_is_refused_with_a_reason(string text) =>
        Assert.NotEmpty(Assert.Throws<FormatException>(() => GraphQLSchema.Read(text)).Message);

    [Theory]
    [InlineData("query Q($id: ID!) { user(id: $id) { id name ...F } me { posts(first: 2) { title } } } fragment F on Node { id }")]
    [InlineData("{ users(role: EDITOR) { __typename } search(text: \"a\") { ... on User { name } ... on Post { title } } }")]
    [InlineData("mutation($t: String!) { addPost(input: {title: $t, tags: [\"a\"], role: GUEST}) { id } }")]
    [InlineData("query($f: Int) { me { posts(first: $f) @include(if: true) { id } } __schema { types { name } } }")]
    [InlineData("query($n: ID! = \"1\") { user(id: $n) { id } }")]
    [InlineData("{ user(id: {{userId}}) { id {{more}} } }")]
    [InlineData("")]
    public void A_good_query_has_no_problems(string query) => Assert.Empty(Problems(query));

    [Theory]
    [InlineData("{ user(id: 1 { id } }", "")]
    [InlineData("{ usr(id: 1) { id } }", "Query has no field usr. Did you mean user?")]
    [InlineData("{ user { id } }", "The field user needs the argument id: ID!.")]
    [InlineData("{ user(id: 1, x: 2) { id } }", "The field user has no argument x.")]
    [InlineData("{ user(id: 1) }", "user is a User: choose its fields with { }.")]
    [InlineData("{ version { x } }", "version is a String: it has no fields to choose.")]
    [InlineData("{ users(role: ADMN) { id } }", "Expected Role. Did you mean ADMIN?")]
    [InlineData("{ users(role: \"ADMIN\") { id } }", "Expected Role. Write one of ADMIN, EDITOR, GUEST without quotes.")]
    [InlineData("{ me { posts(first: \"2\") { id } } }", "Expected Int.")]
    [InlineData("{ user(id: null) { id } }", "ID! cannot be null.")]
    [InlineData("mutation { addPost(input: {tags: []}) { id } }", "PostInput needs title: String!.")]
    [InlineData("mutation { addPost(input: {title: \"a\", nme: 1}) { id } }", "PostInput has no field nme.")]
    [InlineData("{ node(pick: {id: 1, name: \"a\"}) { id } }", "Pick takes exactly one field (@oneOf).")]
    [InlineData("{ user(id: $id) { id } }", "$id is not declared.")]
    [InlineData("query($id: ID!, $z: Int) { user(id: $id) { id } }", "$z is never used.")]
    [InlineData("query($id: ID) { user(id: $id) { id } }", "$id is ID, but ID! is expected here.")]
    [InlineData("query($id: Strng) { version }", "Unknown type Strng. Did you mean String?")]
    [InlineData("{ me { ...G } }", "There is no fragment named G.")]
    [InlineData("{ version } fragment F on User { id }", "Fragment F is never used.")]
    [InlineData("{ me { ...F } } fragment F on User { posts { author { ...F } } }", "Fragment F spreads itself.")]
    [InlineData("{ me { ... on Other { x } } }", "A User is never a Other.")]
    [InlineData("{ version } { version }", "Name every operation when the query has more than one.")]
    [InlineData("query A { version } query A { version }", "There is already an operation named A.")]
    [InlineData("{ version @nope }", "Unknown directive @nope.")]
    [InlineData("subscription { tick postAdded { id } }", "A subscription can select only one top-level field.")]
    public void A_mistake_is_reported(string query, string message) => Assert.Contains(Problems(query), p => p.StartsWith(message));

    [Fact]
    public void A_problem_points_at_the_text()
    {
        var p = Assert.Single(GraphQLValidator.Check("{\n  {{x}}\n  usr\n}", Schema));
        Assert.Equal(("{\n  {{x}}\n  ".Length, 3), (p.Start, p.Length));
    }

    [Theory]
    [InlineData("""{"id": "1"}""", "")]
    [InlineData("""{"id": {{id}}}""", "")]
    [InlineData("""{"id": "{{id}}", "role": "{{role}}"}""", "")]
    [InlineData("{}", "$id (ID!) needs a value.")]
    [InlineData("""{"id": 1, "x": 2}""", "\"x\" is not a variable of this operation.")]
    [InlineData("""{"id": 1, "role": "NOPE"}""", "$role is not a valid Role.")]
    [InlineData("""{"id": 1, "input": {"tags": [1]}}""", "$input.tags[0] is not a valid String.")]
    [InlineData("""{"id": 1""", "The variables are not valid JSON (line 1).")]
    [InlineData("[]", "The variables must be a JSON object.")]
    [InlineData("""{"id": 1, "id": 2}""", "The variables JSON gives a name twice.")]
    public void Variables_are_checked_against_the_operation(string json, string message)
    {
        var problems = GraphQLValidator.CheckVariables("query($id: ID!, $role: Role, $input: PostInput) { version }", null, json, Schema);
        if (message == "") Assert.Empty(problems); else Assert.Contains(message, problems);
    }

    [Theory]
    [InlineData("{ us| }", "user,users,version|!", "users,user")]
    [InlineData("{ user(id: 1) { | } }", "", "id,name,role,posts,__typename")]
    [InlineData("{ user(id: 1) { name po| ", "", "posts")]
    [InlineData("{ u: user(| ", "", "id")]
    [InlineData("{ users(role: |", "", "ADMIN,EDITOR,GUEST")]
    [InlineData("mutation { addPost(input: { ti|", "", "title")]
    [InlineData("mutation { addPost(input: { title: \"a\", role: E|", "", "EDITOR")]
    [InlineData("query Q($id: PostI|", "", "PostInput")]
    [InlineData("{ search(text: \"a\") { ... on | ", "", "Hit,Post,User")]
    [InlineData("{ me { ...| } } fragment Bits on User { id }", "", "on,Bits")]
    [InlineData("{ me @inc| }", "", "include")]
    [InlineData("query($id: ID!) { user(id: $|", "", "$id")]
    [InlineData("sub|", "", "subscription")]
    [InlineData("subscription { post|", "", "postAdded")]
    public void Completion_offers_what_fits_at_the_caret(string query, string _, string expected) =>
        Assert.Equal(expected.Split(',').Order(), Offered(query).Order());

    [Theory]
    [InlineData("{ user(id: \"us|\") { id } }")]
    [InlineData("{ me # us|\n }")]
    [InlineData("{ {{us|}} }")]
    public void Completion_stays_out_of_strings_comments_and_variables(string query) => Assert.Empty(Offered(query));

    [Fact]
    public void Describe_explains_the_name_under_the_pointer()
    {
        const string query = "{ me { posts(first: 1) { id } role } }";
        Assert.Equal("posts(first: Int = 10, after: ID): [Post!]!\nNewest first", GraphQLCompletion.Describe(query, query.IndexOf("posts"), Schema));
        Assert.Equal("first: Int = 10", GraphQLCompletion.Describe(query, query.IndexOf("first"), Schema));
        Assert.Null(GraphQLCompletion.Describe(query, 0, Schema));
    }

    [Theory]
    [InlineData("", "me/name", null, "query {\n  me {\n    name\n  }\n}\n")]
    [InlineData("", "me", null, "query {\n  me {\n    id\n  }\n}\n")]
    [InlineData("", "user", null, "query {\n  user(id: \"\") {\n    id\n  }\n}\n")]
    [InlineData("{ version }", "me/name", null, "{ version\n  me {\n    name\n  }\n}")]
    [InlineData("{\n  me { id } # mine\n}", "me/name", null, "{\n  me { id\n    name\n  } # mine\n}")]
    [InlineData("{\n  version\n  me {\n    id\n  }\n}\n", "me/id", null, "{\n  version\n}\n")]
    [InlineData("{ version }", "version", null, "")]
    [InlineData("{ me { posts { id } } }", "me/posts", "first", "{ me { posts(first: 0) { id } } }")]
    [InlineData("{ me { posts(first: 0) { id } } }", "me/posts", "after", "{ me { posts(first: 0, after: \"\") { id } } }")]
    [InlineData("{ me { posts(first: 0, after: \"\") { id } } }", "me/posts", "after", "{ me { posts(first: 0) { id } } }")]
    [InlineData("{ me { posts(first: 0) { id } } }", "me/posts", "first", "{ me { posts { id } } }")]
    [InlineData("{ me { posts(first: 0 # why\n  after: \"\") { id } } }", "me/posts", "after", "{ me { posts(first: 0 # why\n  ) { id } } }")]
    [InlineData("mutation M { addPost(input: {title: \"\"}) { id } }", "version", null, "mutation M { addPost(input: {title: \"\"}) { id } }\n\nquery Version {\n  version\n}\n")]
    public void The_explorer_edits_only_what_it_adds_or_removes(string query, string path, string? argument, string expected)
    {
        var edited = GraphQLQueryEdits.Toggle(query, null, "query", path.Split('/'), argument, Schema);
        Assert.Equal(expected, edited);
        Assert.Null(GraphQLDocuments.Parse(edited!).Error);
    }

    [Fact]
    public void The_explorer_knows_what_is_selected_and_refuses_a_broken_query()
    {
        Assert.Equal(["me", "me/posts", "me/posts(first)", "me/posts/id"], GraphQLQueryEdits.Selected("{ me { posts(first: 1) { id } } }", null, "query").Order(StringComparer.Ordinal));
        Assert.Null(GraphQLQueryEdits.Toggle("{ me {", null, "query", ["version"], null, Schema));
    }

    [Fact]
    public void Fill_variables_adds_examples_and_keeps_values()
    {
        var filled = GraphQLQueryEdits.FillVariables("query($id: ID!, $input: PostInput) { version }", null, """{"id": "7"}""", Schema);
        using var doc = JsonDocument.Parse(filled!);
        Assert.Equal("7", doc.RootElement.GetProperty("id").GetString());
        Assert.Equal("ADMIN", doc.RootElement.GetProperty("input").GetProperty("role").GetString());
        Assert.Null(GraphQLQueryEdits.FillVariables("query($id: ID!) { version }", null, "{ broken", Schema));
        Assert.Null(GraphQLQueryEdits.FillVariables("query($id: ID!, $n: Int) { version }", null, """{"id":1,"id":2}""", Schema));   // JsonObject would throw on it later
        Assert.Equal("{\n  \"id\": {{id}},\n  \"n\": 0\n}", GraphQLQueryEdits.FillVariables("query($id: ID!, $n: Int) { version }", null, """{"id": {{id}}}""", Schema));
    }

    [Theory]
    [InlineData("{ version }", "query Version { version }")]
    [InlineData("query($id: ID!) { user(id: $id) { id } }", "query User($id: ID!) { user(id: $id) { id } }")]
    [InlineData("# mine\nquery { version }", "# mine\nquery Version { version }")]
    public void A_second_operation_gives_the_first_a_name(string query, string named)
    {
        var edited = GraphQLQueryEdits.Toggle(query, null, "mutation", ["addPost"], null, Schema)!;
        Assert.StartsWith(named + "\n\nmutation AddPost {", edited);
        Assert.Empty(GraphQLValidator.Check(edited, Schema));
    }

    [Theory]
    [InlineData("{{wholeQuery}}")]
    [InlineData("query($id: {{T}}) { user(id: $id) { id } }")]
    public void What_a_variable_holds_is_not_guessed(string query) => Assert.Empty(GraphQLValidator.Check(query, Schema));

    [Theory]
    [InlineData("query")]
    [InlineData("mutation")]
    [InlineData("subscription")]
    public void An_operation_made_for_a_root_field_is_valid(string type)
    {
        foreach (var field in Schema.Root(type)!.Fields)
        {
            var (query, variables) = GraphQLQueryEdits.ForField(type, field, Schema);
            Assert.Empty(Problems(query));
            Assert.Empty(GraphQLValidator.CheckVariables(query, null, variables, Schema));
        }
    }

    [Fact]
    public void The_new_fields_are_stored_copied_and_left_out_when_empty()
    {
        var plain = new RequestDef { Id = "1", BodyType = BodyType.GraphQL, GraphQLQuery = "{ a }" };
        Assert.DoesNotContain("GraphQLOperation", JsonSerializer.Serialize(plain));
        Assert.DoesNotContain("GraphQLFiles", JsonSerializer.Serialize(plain));
        Assert.DoesNotContain("GraphQLTransport", JsonSerializer.Serialize(plain));
        var hash = plain.ContentHash();
        plain.GraphQLConnectionParams = """{"token":"s"}""";
        Assert.Equal(hash, plain.ContentHash());   // a secret is not shared content
        Assert.Null(Ghostman.Core.Sharing.SyncSecrets.ForUpload(plain).GraphQLConnectionParams);

        var full = new RequestDef { Id = "1", BodyType = BodyType.GraphQL, GraphQLOperation = "A", GraphQLSchemaSource = "s.graphql", GraphQLPersisted = true,
            GraphQLTransport = GraphQLTransport.ServerSentEvents, GraphQLSubscriptionUrl = "ws://x", GraphQLConnectionParams = "{}" };
        full.GraphQLFiles.Add(new() { Key = "file", Value = "a.png", IsFile = true });
        var json = JsonSerializer.Serialize(full);
        Assert.Equal(json, JsonSerializer.Serialize(full.Clone()));
        Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<RequestDef>(json)));
        Assert.Equal("GQL", full.Badge);
    }

    [Fact]
    public void Connection_params_are_encrypted_on_disk_and_come_back()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ghostman-{Guid.NewGuid():N}.json");
        try
        {
            var data = new AppData();
            var collection = new Collection { Name = "C" };
            collection.Requests.Add(new RequestDef { BodyType = BodyType.GraphQL, GraphQLOperation = "A", GraphQLConnectionParams = """{"token":"s3cret"}""" });
            data.Collections.Add(collection);
            new Ghostman.Core.Storage.JsonAppDataStore(path, TestKeys.Fixed).Save(data);

            Assert.DoesNotContain("s3cret", File.ReadAllText(path));
            var loaded = new Ghostman.Core.Storage.JsonAppDataStore(path, TestKeys.Fixed).Load().Collections.Single(c => c.Name == "C").Requests.Single();
            Assert.Equal(("A", """{"token":"s3cret"}"""), (loaded.GraphQLOperation, loaded.GraphQLConnectionParams));
        }
        finally { File.Delete(path); }
    }
}
