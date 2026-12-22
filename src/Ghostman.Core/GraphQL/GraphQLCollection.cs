using Ghostman.Core.Models;

namespace Ghostman.Core.GraphQL;

/// <summary>Turns a schema into a collection with one request per query, mutation and subscription (ADR 0094).</summary>
public static class GraphQLCollection
{
    /// <param name="template">The request the schema was loaded with: its URL, headers and settings go into every request.</param>
    /// <param name="auth">The auth it is sent with; it becomes the collection's, which the requests inherit.</param>
    public static Collection Create(string name, GraphQLSchema schema, RequestDef template, AuthDef auth)
    {
        var collection = new Collection { Name = name, Auth = auth.Clone() };
        foreach (var (operation, folderName) in new[] { ("query", "Queries"), ("mutation", "Mutations"), ("subscription", "Subscriptions") })
        {
            if (schema.Root(operation) is not { Fields.Count: > 0 } root) continue;
            var folder = collection.AddFolder(folderName);
            foreach (var field in root.Fields)
            {
                var request = template.Clone();
                request.ResetIdentity();
                request.Name = field.Name;
                request.FolderId = folder.Id;
                request.Method = "POST";
                request.BodyType = BodyType.GraphQL;
                request.Auth = new AuthDef { Type = AuthType.Inherit };
                request.PreRequestScript = request.PostResponseScript = null;
                request.Documentation = field.Description;
                request.GraphQLOperation = null;
                request.GraphQLFiles.Clear();
                request.SavedResponses.Clear();
                (request.GraphQLQuery, request.GraphQLVariables) = GraphQLQueryEdits.ForField(operation, field, schema);
                collection.Requests.Add(request);
            }
        }
        return collection;
    }
}
