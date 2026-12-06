using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>
/// Which body a request sends. Raw is first (the default) so data saved before body types existed,
/// which only has a raw <c>Body</c> string, keeps working unchanged.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BodyType { Raw, UrlEncoded, FormData, GraphQL, Binary }
