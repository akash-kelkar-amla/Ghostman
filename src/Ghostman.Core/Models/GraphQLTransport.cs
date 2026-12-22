using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>
/// How a GraphQL subscription connects (ADR 0094). Auto offers the server both WebSocket protocols; the legacy one is
/// the subscriptions-transport-ws library's <c>graphql-ws</c>. Auto is first, the default, and is not stored.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GraphQLTransport { Auto, WebSocket, LegacyWebSocket, ServerSentEvents }
