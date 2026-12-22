using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>
/// The protocol a request speaks (ADR 0080; ADR 0079 adds WebSocket). Http is first, the default, and is not stored,
/// so requests saved before kinds existed load and hash unchanged.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RequestKind { Http, Grpc }
